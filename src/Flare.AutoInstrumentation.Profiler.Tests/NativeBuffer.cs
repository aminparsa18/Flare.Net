using System.Buffers.Binary;
using System.Text;

namespace Flare.AutoInstrumentation.Profiler.Tests;

/// <summary>
/// Writes buffers in the native profiler's format (big-endian integers, UTF-16 strings with a
/// 16-bit char count, frame codes negative to define and positive to reuse), so the parser is
/// tested against the layout the C++ side writes rather than against its own reader.
/// </summary>
internal sealed class NativeBuffer
{
    private readonly List<byte> _bytes = [];
    private readonly Dictionary<string, short> _codes = [];

    public byte[] ToArray() => [.. _bytes];

    public NativeBuffer StartBatch(long timestampMilliseconds, int version = 2)
    {
        _codes.Clear();
        Byte(0x01).Int32(version).Int64(timestampMilliseconds);
        return this;
    }

    public NativeBuffer EndBatch() => Byte(0x06);

    public NativeBuffer Stats() => Byte(0x07).Int32(120).Int32(3).Int32(40).Int32(0);

    public NativeBuffer ThreadSample(string thread, string traceId, string spanId, params string[] leafFirstFrames)
    {
        Byte(0x02).String(thread);
        Ids(traceId, spanId);
        return Frames(leafFirstFrames);
    }

    public NativeBuffer AllocationSample(long timestampMilliseconds, long bytes, string type, string thread, string traceId, string spanId, params string[] leafFirstFrames)
    {
        _codes.Clear();
        Byte(0x08).Int64(timestampMilliseconds).Int64(bytes).String(type).String(thread);
        Ids(traceId, spanId);
        return Frames(leafFirstFrames);
    }

    public NativeBuffer Byte(byte value)
    {
        _bytes.Add(value);
        return this;
    }

    public NativeBuffer Int16(short value)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(b, value);
        _bytes.AddRange(b.ToArray());
        return this;
    }

    private NativeBuffer Int32(int value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, value);
        _bytes.AddRange(b.ToArray());
        return this;
    }

    private NativeBuffer Int64(long value)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(b, value);
        _bytes.AddRange(b.ToArray());
        return this;
    }

    private NativeBuffer String(string value)
    {
        Int16((short)value.Length);
        _bytes.AddRange(Encoding.Unicode.GetBytes(value));
        return this;
    }

    /// <summary>Ids the way the managed side hands them to native code: each hex half parsed as a number.</summary>
    private void Ids(string traceId, string spanId)
    {
        Int64(traceId.Length == 0 ? 0 : (long)Convert.ToUInt64(traceId[..16], 16));
        Int64(traceId.Length == 0 ? 0 : (long)Convert.ToUInt64(traceId[16..], 16));
        Int64(spanId.Length == 0 ? 0 : (long)Convert.ToUInt64(spanId, 16));
    }

    private NativeBuffer Frames(string[] frames)
    {
        foreach (var frame in frames)
        {
            if (_codes.TryGetValue(frame, out var code))
            {
                Int16(code);
            }
            else
            {
                code = (short)(_codes.Count + 1);
                _codes[frame] = code;
                Int16((short)-code).String(frame);
            }
        }
        return Int16(0);
    }
}
