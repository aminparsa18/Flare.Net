using System.Buffers.Binary;
using System.Text;

namespace Flare.AutoInstrumentation.Profiler;

/// <summary>One captured stack, with the span that was active on the thread when it was taken.</summary>
internal sealed class ThreadSample
{
    public required long TimestampMilliseconds { get; init; }

    public required ulong TraceIdHigh { get; init; }

    public required ulong TraceIdLow { get; init; }

    public required ulong SpanId { get; init; }

    public required string ThreadName { get; init; }

    /// <summary>Leaf first, as the native walker captures them and as OTLP stacks are ordered.</summary>
    public List<string> Frames { get; } = [];

    /// <summary>Bytes allocated, for an allocation sample; 0 for a thread sample.</summary>
    public long AllocationBytes { get; init; }

    public bool HasSpan => SpanId != 0 && (TraceIdHigh != 0 || TraceIdLow != 0);
}

/// <summary>
/// Reads the buffers the auto-instrumentation's native profiler fills: big-endian integers,
/// UTF-16 strings with a 16-bit length, and frame names coded per batch (a negative code defines
/// a name, a positive code repeats one). Mirrors the upstream reference parser
/// (test/.../TestApplication.ContinuousProfiler/Exporter/SampleNativeFormatParser.cs, v1.21.0),
/// but every read is bounds-checked: a truncated or unknown buffer ends the batch with the samples
/// read so far instead of throwing into the host application.
/// </summary>
internal static class NativeSampleParser
{
    /// <summary>The auto-instrumentation's own export thread; its stacks are the profiler, not the app.</summary>
    public const string ProfilerThreadName = "OpenTelemetry Continuous Profiler Thread";

    public const int ThreadSamplesVersion = 2;

    private const byte StartBatch = 0x01;
    private const byte StartSample = 0x02;
    private const byte EndBatch = 0x06;
    private const byte BatchStats = 0x07;
    private const byte AllocationSample = 0x08;

    public static List<ThreadSample> ParseThreadSamples(ReadOnlySpan<byte> buffer)
    {
        var samples = new List<ThreadSample>();
        var codes = new Dictionary<int, string>();
        var reader = new Reader(buffer);
        long batchTimestamp = 0;
        var inBatch = false;

        while (reader.TryReadByte(out var opCode))
        {
            switch (opCode)
            {
                case StartBatch:
                    if (!reader.TryReadInt32(out var version) || version != ThreadSamplesVersion
                        || !reader.TryReadInt64(out batchTimestamp))
                    {
                        // A format this parser doesn't know: nothing after it can be trusted.
                        return samples;
                    }
                    codes.Clear();
                    inBatch = true;
                    break;

                case StartSample:
                    if (!inBatch || !TryReadSample(ref reader, codes, batchTimestamp, out var sample))
                    {
                        return samples;
                    }
                    if (sample is not null)
                    {
                        samples.Add(sample);
                    }
                    break;

                case EndBatch:
                    inBatch = false;
                    break;

                case BatchStats:
                    // Suspension time, thread count, frame count, cache misses: not exported.
                    if (!reader.TrySkip(16))
                    {
                        return samples;
                    }
                    break;

                default:
                    return samples;
            }
        }

        return samples;
    }

    public static List<ThreadSample> ParseAllocationSamples(ReadOnlySpan<byte> buffer)
    {
        var samples = new List<ThreadSample>();
        var codes = new Dictionary<int, string>();
        var reader = new Reader(buffer);

        while (reader.TryReadByte(out var opCode))
        {
            if (opCode != AllocationSample
                || !reader.TryReadInt64(out var timestamp)
                || !reader.TryReadInt64(out var size)
                || !reader.TryReadString(out _) // allocated type name, not exported
                || !reader.TryReadString(out var threadName)
                || !reader.TryReadUInt64(out var traceIdHigh)
                || !reader.TryReadUInt64(out var traceIdLow)
                || !reader.TryReadUInt64(out var spanId))
            {
                return samples;
            }

            var sample = new ThreadSample
            {
                TimestampMilliseconds = timestamp,
                TraceIdHigh = traceIdHigh,
                TraceIdLow = traceIdLow,
                SpanId = spanId,
                ThreadName = threadName,
                AllocationBytes = size,
            };

            // Each allocation sample codes its frame names on its own.
            codes.Clear();
            if (!TryReadFrames(ref reader, codes, sample.Frames))
            {
                return samples;
            }
            if (threadName != ProfilerThreadName && sample.Frames.Count > 0)
            {
                samples.Add(sample);
            }
        }

        return samples;
    }

    /// <summary>Reads one thread sample; <paramref name="sample"/> is null for one that is skipped, not malformed.</summary>
    private static bool TryReadSample(ref Reader reader, Dictionary<int, string> codes, long timestamp, out ThreadSample? sample)
    {
        sample = null;
        if (!reader.TryReadString(out var threadName)
            || !reader.TryReadUInt64(out var traceIdHigh)
            || !reader.TryReadUInt64(out var traceIdLow)
            || !reader.TryReadUInt64(out var spanId))
        {
            return false;
        }

        var parsed = new ThreadSample
        {
            TimestampMilliseconds = timestamp,
            TraceIdHigh = traceIdHigh,
            TraceIdLow = traceIdLow,
            SpanId = spanId,
            ThreadName = threadName,
        };
        if (!TryReadFrames(ref reader, codes, parsed.Frames))
        {
            return false;
        }

        // Frame names coded in a skipped sample are still read above: later samples reuse them.
        if (parsed.Frames.Count > 0 && threadName != ProfilerThreadName)
        {
            sample = parsed;
        }
        return true;
    }

    /// <summary>Reads frame codes up to the terminating 0.</summary>
    private static bool TryReadFrames(ref Reader reader, Dictionary<int, string> codes, List<string> frames)
    {
        while (true)
        {
            if (!reader.TryReadInt16(out var code))
            {
                return false;
            }
            if (code == 0)
            {
                return true;
            }
            if (code < 0)
            {
                if (!reader.TryReadString(out var name))
                {
                    return false;
                }
                codes[-code] = name;
                frames.Add(name);
            }
            else if (codes.TryGetValue(code, out var known))
            {
                frames.Add(known);
            }
            else
            {
                return false;
            }
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> buffer)
    {
        private readonly ReadOnlySpan<byte> _buffer = buffer;
        private int _position;

        public bool TryReadByte(out byte value)
        {
            if (_position >= _buffer.Length)
            {
                value = 0;
                return false;
            }
            value = _buffer[_position++];
            return true;
        }

        public bool TrySkip(int count)
        {
            if (_buffer.Length - _position < count)
            {
                return false;
            }
            _position += count;
            return true;
        }

        public bool TryReadInt16(out short value)
        {
            value = 0;
            if (_buffer.Length - _position < 2)
            {
                return false;
            }
            value = BinaryPrimitives.ReadInt16BigEndian(_buffer[_position..]);
            _position += 2;
            return true;
        }

        public bool TryReadInt32(out int value)
        {
            value = 0;
            if (_buffer.Length - _position < 4)
            {
                return false;
            }
            value = BinaryPrimitives.ReadInt32BigEndian(_buffer[_position..]);
            _position += 4;
            return true;
        }

        public bool TryReadInt64(out long value)
        {
            var ok = TryReadUInt64(out var raw);
            value = unchecked((long)raw);
            return ok;
        }

        public bool TryReadUInt64(out ulong value)
        {
            value = 0;
            if (_buffer.Length - _position < 8)
            {
                return false;
            }
            value = BinaryPrimitives.ReadUInt64BigEndian(_buffer[_position..]);
            _position += 8;
            return true;
        }

        public bool TryReadString(out string value)
        {
            value = string.Empty;
            if (!TryReadInt16(out var chars) || chars < 0 || _buffer.Length - _position < chars * 2)
            {
                return false;
            }
            value = Encoding.Unicode.GetString(_buffer.Slice(_position, chars * 2));
            _position += chars * 2;
            return true;
        }
    }
}
