using Flare.Ingest.Model;
using Flare.Ingest.Otlp;
using OpenTelemetry.Proto.Collector.Profiles.V1Development;
using Xunit;

namespace Flare.AutoInstrumentation.Profiler.Tests;

/// <summary>
/// The hand-written protobuf is only right if Flare reads it back: every test here decodes with
/// Flare.Ingest's generated parser and maps with its <see cref="OtlpProfilesMapper"/>.
/// </summary>
public class ProfileRequestEncoderTests
{
    private const string TraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string SpanId = "b7ad6b7169203331";

    private static readonly KeyValuePair<string, object>[] Resource =
    [
        new("service.name", "checkout"),
        new("service.instance.id", "pod-7"),
        new("process.pid", 4242L),
        new("telemetry.sdk.language", "dotnet"),
    ];

    [Fact]
    public void ThreadSamples_RoundTripThroughFlareIngest_WithSpanLinksInW3CForm()
    {
        var buffer = new NativeBuffer()
            .StartBatch(1_766_000_000_000)
            .ThreadSample("worker", TraceId, SpanId, "Shop.Db.Query", "Shop.Orders.Get", "Main")
            .ThreadSample("timer", "", "", "Thread.Sleep", "Main")
            .EndBatch()
            .ToArray();
        var samples = NativeSampleParser.ParseThreadSamples(buffer);

        var records = MapThroughIngest(ProfileRequestEncoder.Encode(samples, ProfileKind.ThreadSamples, 1_000_000_000, Resource, "0.1.0"));

        Assert.Equal(2, records.Count);
        var linked = records[0];
        Assert.Equal("checkout", linked.ServiceName);
        Assert.Equal("samples", linked.SampleType);
        Assert.Equal("count", linked.SampleUnit);
        Assert.Equal(1, linked.Value);
        Assert.Equal(["Main", "Shop.Orders.Get", "Shop.Db.Query"], linked.Stack); // Flare stores root first
        Assert.Equal(TraceId, linked.TraceId);
        Assert.Equal(SpanId, linked.SpanId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_766_000_000_000), linked.Timestamp);
        Assert.Equal(1_000_000_000UL, linked.DurationNano);
        Assert.Equal("worker", linked.SampleAttributes["thread.name"]);
        Assert.Equal("pod-7", linked.ResourceAttributes["service.instance.id"]);
        Assert.Equal("4242", linked.ResourceAttributes["process.pid"]);

        Assert.Null(records[1].TraceId);
        Assert.Null(records[1].SpanId);
        Assert.Equal(["Main", "Thread.Sleep"], records[1].Stack);
        Assert.Equal("timer", records[1].SampleAttributes["thread.name"]);
    }

    [Fact]
    public void ThreadSamples_ProfileCarriesPeriodScopeAndADeduplicatedDictionary()
    {
        var buffer = new NativeBuffer()
            .StartBatch(5)
            .ThreadSample("a", TraceId, SpanId, "Leaf", "Main")
            .ThreadSample("b", TraceId, SpanId, "Leaf", "Main")
            .ThreadSample("c", "", "", "Main")
            .EndBatch()
            .ToArray();
        var request = ExportProfilesServiceRequest.Parser.ParseFrom(ProfileRequestEncoder.Encode(
            NativeSampleParser.ParseThreadSamples(buffer), ProfileKind.ThreadSamples, 250_000_000, Resource, "0.1.0"));

        var dictionary = request.Dictionary;
        var scope = Assert.Single(Assert.Single(request.ResourceProfiles).ScopeProfiles);
        var profile = Assert.Single(scope.Profiles);
        Assert.Equal(ProfileRequestEncoder.ScopeName, scope.Scope.Name);
        Assert.Equal("0.1.0", scope.Scope.Version);
        Assert.Equal("cpu", dictionary.StringTable[profile.PeriodType.TypeStrindex]);
        Assert.Equal("nanoseconds", dictionary.StringTable[profile.PeriodType.UnitStrindex]);
        Assert.Equal(250_000_000, profile.Period);

        // Zero entries first, then one link, two stacks and two frames shared across samples.
        Assert.Equal(string.Empty, dictionary.StringTable[0]);
        Assert.Equal(2, dictionary.LinkTable.Count);
        Assert.Equal(3, dictionary.StackTable.Count);
        Assert.Equal(3, dictionary.LocationTable.Count);
        Assert.Equal(3, dictionary.FunctionTable.Count);
        Assert.Single(dictionary.MappingTable);
        Assert.Equal(profile.Samples[0].StackIndex, profile.Samples[1].StackIndex);
        Assert.Equal(profile.Samples[0].LinkIndex, profile.Samples[1].LinkIndex);
        Assert.Equal(0, profile.Samples[2].LinkIndex);

        var frameType = dictionary.AttributeTable[Assert.Single(dictionary.LocationTable[1].AttributeIndices)];
        Assert.Equal("profile.frame.type", dictionary.StringTable[frameType.KeyStrindex]);
        Assert.Equal("dotnet", frameType.Value.StringValue);
    }

    [Fact]
    public void AllocationSamples_KeepTheirBytesAndOwnTimestamps()
    {
        var buffer = new NativeBuffer()
            .AllocationSample(1_000, 4096, "System.Byte[]", "w", TraceId, SpanId, "Rent", "Main")
            .AllocationSample(3_000, 128, "System.String", "w", "", "", "Concat", "Main")
            .ToArray();

        var records = MapThroughIngest(ProfileRequestEncoder.Encode(
            NativeSampleParser.ParseAllocationSamples(buffer), ProfileKind.Allocations, 0, Resource, null));

        Assert.Equal([4096L, 128L], records.Select(r => r.Value));
        Assert.All(records, r => Assert.Equal("allocations", r.SampleType));
        Assert.All(records, r => Assert.Equal("bytes", r.SampleUnit));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_000), records[0].Timestamp);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(3_000), records[1].Timestamp);
        Assert.Equal(2_000_000_000UL, records[0].DurationNano);
        Assert.Equal(SpanId, records[0].SpanId);
        Assert.Equal(["Main", "Concat"], records[1].Stack);
    }

    [Fact]
    public void ResourceAttributes_OfEveryValueTypeSurviveEncoding()
    {
        KeyValuePair<string, object>[] resource =
        [
            new("service.name", "säljare ✓"), // non-ASCII: UTF-8 byte length, not char count
            new("flag", true),
            new("ratio", 0.25),
            new("count", 7),
            new("tags", new[] { "a", "b" }),
            new("big", new string('x', 300)), // a length prefix wider than one byte
        ];
        var samples = NativeSampleParser.ParseThreadSamples(
            new NativeBuffer().StartBatch(1).ThreadSample("t", "", "", "F").EndBatch().ToArray());

        var request = ExportProfilesServiceRequest.Parser.ParseFrom(
            ProfileRequestEncoder.Encode(samples, ProfileKind.ThreadSamples, 1, resource, null));

        var attributes = request.ResourceProfiles[0].Resource.Attributes.ToDictionary(a => a.Key, a => a.Value);
        Assert.Equal("säljare ✓", attributes["service.name"].StringValue);
        Assert.True(attributes["flag"].BoolValue);
        Assert.Equal(0.25, attributes["ratio"].DoubleValue);
        Assert.Equal(7, attributes["count"].IntValue);
        Assert.Equal(["a", "b"], attributes["tags"].ArrayValue.Values.Select(v => v.StringValue));
        Assert.Equal(300, attributes["big"].StringValue.Length);
    }

    [Fact]
    public void DeepStacks_EncodeEveryFrame()
    {
        var frames = Enumerable.Range(0, 512).Select(i => $"Frame{i}").ToArray();
        var samples = NativeSampleParser.ParseThreadSamples(
            new NativeBuffer().StartBatch(1).ThreadSample("t", "", "", frames).EndBatch().ToArray());

        var record = Assert.Single(MapThroughIngest(
            ProfileRequestEncoder.Encode(samples, ProfileKind.ThreadSamples, 1, Resource, null)));

        Assert.Equal(512, record.Stack.Count);
        Assert.Equal("Frame511", record.Stack[0]);
        Assert.Equal("Frame0", record.Stack[^1]);
    }

    private static List<ProfileSampleRecord> MapThroughIngest(byte[] payload) =>
        [.. OtlpProfilesMapper.Map(ExportProfilesServiceRequest.Parser.ParseFrom(payload), DateTimeOffset.UnixEpoch)];
}
