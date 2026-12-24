using Xunit;

namespace Flare.AutoInstrumentation.Profiler.Tests;

public class NativeSampleParserTests
{
    private const string TraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string SpanId = "b7ad6b7169203331";

    [Fact]
    public void ThreadSamples_ReadIdsFramesAndReusedFrameCodes()
    {
        var buffer = new NativeBuffer()
            .StartBatch(1_766_000_000_123)
            .ThreadSample("worker", TraceId, SpanId, "Shop.Db.Query", "Shop.Orders.Get", "Main")
            .ThreadSample("idle", "", "", "Thread.Sleep", "Main")
            .Stats()
            .EndBatch()
            .ToArray();

        var samples = NativeSampleParser.ParseThreadSamples(buffer);

        Assert.Equal(2, samples.Count);
        var first = samples[0];
        Assert.Equal(1_766_000_000_123, first.TimestampMilliseconds);
        Assert.Equal("worker", first.ThreadName);
        Assert.Equal(0x0af7651916cd43ddUL, first.TraceIdHigh);
        Assert.Equal(0x8448eb211c80319cUL, first.TraceIdLow);
        Assert.Equal(0xb7ad6b7169203331UL, first.SpanId);
        Assert.True(first.HasSpan);
        Assert.Equal(["Shop.Db.Query", "Shop.Orders.Get", "Main"], first.Frames);

        // "Main" is written as a positive code the second time: it must resolve, not end the batch.
        Assert.Equal(["Thread.Sleep", "Main"], samples[1].Frames);
        Assert.False(samples[1].HasSpan);
    }

    [Fact]
    public void ThreadSamples_SkipTheProfilerThreadAndEmptyStacks_ButKeepTheirFrameCodes()
    {
        var buffer = new NativeBuffer()
            .StartBatch(1)
            .ThreadSample(NativeSampleParser.ProfilerThreadName, "", "", "Exporter.Run", "Main")
            .ThreadSample("blocked", "", "")
            .ThreadSample("app", "", "", "Work", "Main")
            .EndBatch()
            .ToArray();

        var samples = NativeSampleParser.ParseThreadSamples(buffer);

        var sample = Assert.Single(samples);
        Assert.Equal("app", sample.ThreadName);
        Assert.Equal(["Work", "Main"], sample.Frames);
    }

    [Fact]
    public void ThreadSamples_FrameCodesResetPerBatch()
    {
        var buffer = new NativeBuffer()
            .StartBatch(1).ThreadSample("a", "", "", "First").EndBatch()
            .StartBatch(2).ThreadSample("b", "", "", "Second").EndBatch()
            .ToArray();

        var samples = NativeSampleParser.ParseThreadSamples(buffer);

        Assert.Equal(["First"], samples[0].Frames);
        Assert.Equal(["Second"], samples[1].Frames);
        Assert.Equal(2, samples[1].TimestampMilliseconds);
    }

    [Fact]
    public void ThreadSamples_UnknownVersionIsNotParsed()
    {
        var buffer = new NativeBuffer().StartBatch(1, version: 3).ThreadSample("a", "", "", "F").ToArray();

        Assert.Empty(NativeSampleParser.ParseThreadSamples(buffer));
    }

    [Fact]
    public void ThreadSamples_TruncatedBufferKeepsTheSamplesBeforeIt()
    {
        var whole = new NativeBuffer()
            .StartBatch(1)
            .ThreadSample("a", "", "", "Complete")
            .ThreadSample("b", "", "", "CutOffSomewhereInHere")
            .ToArray();

        for (var cut = whole.Length - 1; cut > 0; cut--)
        {
            var samples = NativeSampleParser.ParseThreadSamples(whole.AsSpan(0, cut));
            Assert.True(samples.Count <= 1);
        }
        Assert.Equal(2, NativeSampleParser.ParseThreadSamples(whole).Count);
    }

    [Fact]
    public void ThreadSamples_UndefinedFrameCodeEndsTheBatch()
    {
        var buffer = new NativeBuffer()
            .StartBatch(1)
            .ThreadSample("a", "", "", "Fine")
            .Byte(0x02) // a second sample whose only frame is a code never defined
            .Int16(0)   // empty thread name
            .ToArray()
            .Concat(new byte[24])            // trace id high/low, span id
            .Concat(new byte[] { 0x00, 0x09 }) // frame code 9, undefined
            .ToArray();

        var sample = Assert.Single(NativeSampleParser.ParseThreadSamples(buffer));
        Assert.Equal(["Fine"], sample.Frames);
    }

    [Fact]
    public void ThreadSamples_UnknownOpCodeEndsTheBatch()
    {
        var buffer = new NativeBuffer()
            .StartBatch(1).ThreadSample("a", "", "", "Kept").Byte(0x7F).ThreadSample("b", "", "", "Lost")
            .ToArray();

        Assert.Equal("a", Assert.Single(NativeSampleParser.ParseThreadSamples(buffer)).ThreadName);
    }

    [Fact]
    public void AllocationSamples_ReadSizeTimestampAndOwnFrameCodes()
    {
        var buffer = new NativeBuffer()
            .AllocationSample(10, 4096, "System.Byte[]", "worker", TraceId, SpanId, "ArrayPool.Rent", "Main")
            .AllocationSample(11, 128, "System.String", "worker", "", "", "Main")
            .AllocationSample(12, 64, "System.String", NativeSampleParser.ProfilerThreadName, "", "", "Exporter")
            .ToArray();

        var samples = NativeSampleParser.ParseAllocationSamples(buffer);

        Assert.Equal(2, samples.Count);
        Assert.Equal(4096, samples[0].AllocationBytes);
        Assert.Equal(10, samples[0].TimestampMilliseconds);
        Assert.Equal(0xb7ad6b7169203331UL, samples[0].SpanId);
        Assert.Equal(["ArrayPool.Rent", "Main"], samples[0].Frames);
        Assert.Equal(["Main"], samples[1].Frames);
        Assert.Equal(11, samples[1].TimestampMilliseconds);
    }
}
