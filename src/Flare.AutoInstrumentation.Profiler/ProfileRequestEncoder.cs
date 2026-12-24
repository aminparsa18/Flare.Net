using System.Buffers.Binary;
using System.Globalization;

namespace Flare.AutoInstrumentation.Profiler;

/// <summary>What one exported profile measures: its sample type, and the sampling period if it has one.</summary>
internal sealed record ProfileKind(string SampleType, string SampleUnit, string? PeriodType, string? PeriodUnit)
{
    /// <summary>Periodic stack sampling of every managed thread: one count per thread per interval.</summary>
    public static ProfileKind ThreadSamples { get; } = new("samples", "count", "cpu", "nanoseconds");

    /// <summary>Sampled allocations, each worth the bytes it allocated.</summary>
    public static ProfileKind Allocations { get; } = new("allocations", "bytes", null, null);
}

/// <summary>
/// Encodes one batch of samples as an OTLP <c>ExportProfilesServiceRequest</c>
/// (opentelemetry-proto v1.11.0, <c>profiles/v1development</c>; field numbers below are from
/// that version). One resource, one scope, one profile; the request-wide dictionary is
/// deduplicated, and every table starts with the zero entry the spec requires.
/// </summary>
internal static class ProfileRequestEncoder
{
    public const string ScopeName = "Flare.AutoInstrumentation.Profiler";

    public static byte[] Encode(
        IReadOnlyList<ThreadSample> samples,
        ProfileKind kind,
        long periodNanoseconds,
        IEnumerable<KeyValuePair<string, object>> resourceAttributes,
        string? scopeVersion)
    {
        var dictionary = new DictionaryBuilder();
        var sampleTypeIndex = dictionary.String(kind.SampleType);
        var sampleUnitIndex = dictionary.String(kind.SampleUnit);
        var periodTypeIndex = kind.PeriodType is null ? 0 : dictionary.String(kind.PeriodType);
        var periodUnitIndex = kind.PeriodUnit is null ? 0 : dictionary.String(kind.PeriodUnit);

        var start = long.MaxValue;
        var end = long.MinValue;
        foreach (var sample in samples)
        {
            start = Math.Min(start, sample.TimestampMilliseconds);
            end = Math.Max(end, sample.TimestampMilliseconds);
        }

        var w = new ProtoWriter();

        // ExportProfilesServiceRequest.resource_profiles = 1
        var resourceProfiles = w.BeginMessage(1);
        {
            // ResourceProfiles.resource = 1
            var resource = w.BeginMessage(1);
            foreach (var (key, value) in resourceAttributes)
            {
                // Resource.attributes = 1 (KeyValue: key = 1, value = 2)
                var attribute = w.BeginMessage(1);
                w.String(1, key);
                WriteAnyValue(w, 2, value);
                w.EndMessage(attribute);
            }
            w.EndMessage(resource);

            // ResourceProfiles.scope_profiles = 2
            var scopeProfiles = w.BeginMessage(2);
            {
                // ScopeProfiles.scope = 1 (InstrumentationScope: name = 1, version = 2)
                var scope = w.BeginMessage(1);
                w.String(1, ScopeName);
                if (!string.IsNullOrEmpty(scopeVersion))
                {
                    w.String(2, scopeVersion);
                }
                w.EndMessage(scope);

                // ScopeProfiles.profiles = 2
                var profile = w.BeginMessage(2);
                WriteProfile(w, samples, dictionary, sampleTypeIndex, sampleUnitIndex,
                    periodTypeIndex, periodUnitIndex, periodNanoseconds, start, end);
                w.EndMessage(profile);
            }
            w.EndMessage(scopeProfiles);
        }
        w.EndMessage(resourceProfiles);

        // ExportProfilesServiceRequest.dictionary = 2
        var dictionaryStart = w.BeginMessage(2);
        dictionary.WriteTo(w);
        w.EndMessage(dictionaryStart);

        return w.ToArray();
    }

    private static void WriteProfile(
        ProtoWriter w,
        IReadOnlyList<ThreadSample> samples,
        DictionaryBuilder dictionary,
        int sampleTypeIndex,
        int sampleUnitIndex,
        int periodTypeIndex,
        int periodUnitIndex,
        long periodNanoseconds,
        long startMilliseconds,
        long endMilliseconds)
    {
        // Profile.sample_type = 1 (ValueType: type_strindex = 1, unit_strindex = 2)
        var sampleType = w.BeginMessage(1);
        w.Int64(1, sampleTypeIndex);
        w.Int64(2, sampleUnitIndex);
        w.EndMessage(sampleType);

        Span<long> one = stackalloc long[1];
        Span<ulong> timestamp = stackalloc ulong[1];
        Span<long> attributes = stackalloc long[1];
        foreach (var sample in samples)
        {
            // Profile.samples = 2
            var sampleStart = w.BeginMessage(2);
            w.Int64(1, dictionary.Stack(sample.Frames)); // stack_index
            attributes[0] = dictionary.Attribute("thread.name", sample.ThreadName);
            w.PackedInt64(2, attributes); // attribute_indices
            if (sample.HasSpan)
            {
                w.Int64(3, dictionary.Link(sample.TraceIdHigh, sample.TraceIdLow, sample.SpanId)); // link_index
            }
            one[0] = sample.AllocationBytes > 0 ? sample.AllocationBytes : 1;
            w.PackedInt64(4, one); // values
            timestamp[0] = MillisecondsToNanoseconds(sample.TimestampMilliseconds);
            w.PackedFixed64(5, timestamp); // timestamps_unix_nano
            w.EndMessage(sampleStart);
        }

        if (samples.Count > 0)
        {
            w.Fixed64(3, MillisecondsToNanoseconds(startMilliseconds)); // time_unix_nano
            // duration_nano = 4: a thread batch is one instant, so the sampling period stands in for it.
            var duration = (endMilliseconds - startMilliseconds) * 1_000_000L;
            w.Varint(4, (ulong)Math.Max(duration, periodNanoseconds));
        }

        if (periodTypeIndex != 0)
        {
            // Profile.period_type = 5
            var periodType = w.BeginMessage(5);
            w.Int64(1, periodTypeIndex);
            w.Int64(2, periodUnitIndex);
            w.EndMessage(periodType);
            w.Int64(6, periodNanoseconds); // period
        }
    }

    private static ulong MillisecondsToNanoseconds(long milliseconds) =>
        milliseconds <= 0 ? 0 : (ulong)milliseconds * 1_000_000UL;

    /// <summary>AnyValue: string_value = 1, bool_value = 2, int_value = 3, double_value = 4, array_value = 5.</summary>
    private static void WriteAnyValue(ProtoWriter w, int field, object? value)
    {
        var start = w.BeginMessage(field);
        switch (value)
        {
            case null:
                break;
            case string s:
                w.String(1, s);
                break;
            case bool b:
                w.Bool(2, b);
                break;
            case sbyte or byte or short or ushort or int or uint or long:
                w.Int64(3, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case float or double:
                w.Double(4, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                break;
            case System.Collections.IEnumerable items:
                // ArrayValue.values = 1
                var array = w.BeginMessage(5);
                foreach (var item in items)
                {
                    WriteAnyValue(w, 1, item);
                }
                w.EndMessage(array);
                break;
            default:
                w.String(1, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                break;
        }
        w.EndMessage(start);
    }

    /// <summary>
    /// The request-wide <c>ProfilesDictionary</c>. A frame name becomes one function and one
    /// location (the native profiler gives names only: no addresses, files or lines).
    /// </summary>
    private sealed class DictionaryBuilder
    {
        private readonly List<string> _strings = [string.Empty];
        private readonly Dictionary<string, int> _stringIndex = new(StringComparer.Ordinal) { [string.Empty] = 0 };
        private readonly Dictionary<string, int> _locationIndex = new(StringComparer.Ordinal);
        private readonly List<int> _locationNames = [0];
        private readonly Dictionary<string, int> _stackIndex = new(StringComparer.Ordinal);
        private readonly List<int[]> _stacks = [[]];
        private readonly Dictionary<(ulong, ulong, ulong), int> _linkIndex = [];
        private readonly List<(ulong High, ulong Low, ulong Span)> _links = [default];
        private readonly Dictionary<(string, string), int> _attributeIndex = [];
        private readonly List<(int Key, string Value)> _attributes = [default];
        private readonly int _frameTypeAttribute;

        public DictionaryBuilder() => _frameTypeAttribute = Attribute("profile.frame.type", "dotnet");

        public int String(string value)
        {
            if (!_stringIndex.TryGetValue(value, out var index))
            {
                index = _strings.Count;
                _strings.Add(value);
                _stringIndex[value] = index;
            }
            return index;
        }

        public int Attribute(string key, string value)
        {
            if (!_attributeIndex.TryGetValue((key, value), out var index))
            {
                index = _attributes.Count;
                _attributes.Add((String(key), value));
                _attributeIndex[(key, value)] = index;
            }
            return index;
        }

        public int Link(ulong traceIdHigh, ulong traceIdLow, ulong spanId)
        {
            if (!_linkIndex.TryGetValue((traceIdHigh, traceIdLow, spanId), out var index))
            {
                index = _links.Count;
                _links.Add((traceIdHigh, traceIdLow, spanId));
                _linkIndex[(traceIdHigh, traceIdLow, spanId)] = index;
            }
            return index;
        }

        public int Stack(List<string> frames)
        {
            if (frames.Count == 0)
            {
                return 0;
            }

            var key = string.Join('\n', frames);
            if (_stackIndex.TryGetValue(key, out var index))
            {
                return index;
            }

            var locations = new int[frames.Count];
            for (var i = 0; i < frames.Count; i++)
            {
                if (!_locationIndex.TryGetValue(frames[i], out var location))
                {
                    location = _locationNames.Count;
                    _locationNames.Add(String(frames[i]));
                    _locationIndex[frames[i]] = location;
                }
                locations[i] = location;
            }

            index = _stacks.Count;
            _stacks.Add(locations);
            _stackIndex[key] = index;
            return index;
        }

        public void WriteTo(ProtoWriter w)
        {
            // mapping_table = 1: only the zero entry, frames carry no binary mapping.
            w.EndMessage(w.BeginMessage(1));

            // location_table = 2 (Location: lines = 3, attribute_indices = 4; Line: function_index = 1).
            // Location i uses function i, so both tables share their indexes.
            Span<long> frameType = [_frameTypeAttribute];
            for (var i = 0; i < _locationNames.Count; i++)
            {
                var location = w.BeginMessage(2);
                if (i > 0)
                {
                    var line = w.BeginMessage(3);
                    w.Int64(1, i);
                    w.EndMessage(line);
                    w.PackedInt64(4, frameType);
                }
                w.EndMessage(location);
            }

            // function_table = 3 (Function: name_strindex = 1)
            foreach (var name in _locationNames)
            {
                var function = w.BeginMessage(3);
                w.Int64(1, name);
                w.EndMessage(function);
            }

            // link_table = 4 (Link: trace_id = 1, span_id = 2). The native profiler passes the
            // W3C ids as the numeric value of their hex halves, so the bytes are big-endian.
            Span<byte> traceId = stackalloc byte[16];
            Span<byte> spanId = stackalloc byte[8];
            for (var i = 0; i < _links.Count; i++)
            {
                var link = w.BeginMessage(4);
                if (i > 0)
                {
                    BinaryPrimitives.WriteUInt64BigEndian(traceId, _links[i].High);
                    BinaryPrimitives.WriteUInt64BigEndian(traceId[8..], _links[i].Low);
                    BinaryPrimitives.WriteUInt64BigEndian(spanId, _links[i].Span);
                    w.Bytes(1, traceId);
                    w.Bytes(2, spanId);
                }
                w.EndMessage(link);
            }

            // string_table = 5
            foreach (var value in _strings)
            {
                w.String(5, value);
            }

            // attribute_table = 6 (KeyValueAndUnit: key_strindex = 1, value = 2)
            for (var i = 0; i < _attributes.Count; i++)
            {
                var attribute = w.BeginMessage(6);
                if (i > 0)
                {
                    w.Int64(1, _attributes[i].Key);
                    var value = w.BeginMessage(2);
                    w.String(1, _attributes[i].Value);
                    w.EndMessage(value);
                }
                w.EndMessage(attribute);
            }

            // stack_table = 7 (Stack: location_indices = 1, packed)
            foreach (var stack in _stacks)
            {
                var stackStart = w.BeginMessage(7);
                if (stack.Length > 0)
                {
                    var values = new long[stack.Length];
                    for (var i = 0; i < stack.Length; i++)
                    {
                        values[i] = stack[i];
                    }
                    w.PackedInt64(1, values);
                }
                w.EndMessage(stackStart);
            }
        }
    }
}
