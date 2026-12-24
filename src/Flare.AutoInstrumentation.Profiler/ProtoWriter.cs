using System.Buffers.Binary;
using System.Text;

namespace Flare.AutoInstrumentation.Profiler;

/// <summary>
/// The few protobuf wire-format writes an OTLP profiles request needs. Hand-written so the plugin
/// brings no Google.Protobuf of its own into a process the auto-instrumentation has already loaded
/// one into (ADR-0290). A nested message is written in place and its length prefix inserted in
/// front of it when it ends.
/// </summary>
internal sealed class ProtoWriter
{
    private const int WireVarint = 0;
    private const int WireFixed64 = 1;
    private const int WireLengthDelimited = 2;

    private byte[] _buffer = new byte[4096];
    private int _length;

    public int Length => _length;

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

    public byte[] ToArray() => WrittenSpan.ToArray();

    /// <summary>Writes a varint field, skipping the proto3 default of zero.</summary>
    public void Varint(int field, ulong value)
    {
        if (value == 0)
        {
            return;
        }
        Tag(field, WireVarint);
        RawVarint(value);
    }

    /// <summary>An int32/int64 field: negative values are sign-extended to 64 bits, as protobuf requires.</summary>
    public void Int64(int field, long value) => Varint(field, unchecked((ulong)value));

    public void Bool(int field, bool value) => Varint(field, value ? 1UL : 0UL);

    public void Fixed64(int field, ulong value)
    {
        if (value == 0)
        {
            return;
        }
        Tag(field, WireFixed64);
        Ensure(8);
        BinaryPrimitives.WriteUInt64LittleEndian(_buffer.AsSpan(_length), value);
        _length += 8;
    }

    public void Double(int field, double value)
    {
        if (value == 0)
        {
            return;
        }
        Fixed64(field, unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));
    }

    /// <summary>A string field. Empty strings are written too: a string table's entry 0 must exist.</summary>
    public void String(int field, string value)
    {
        Tag(field, WireLengthDelimited);
        var byteCount = Encoding.UTF8.GetByteCount(value);
        RawVarint((ulong)byteCount);
        Ensure(byteCount);
        _length += Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_length));
    }

    public void Bytes(int field, ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty)
        {
            return;
        }
        Tag(field, WireLengthDelimited);
        RawVarint((ulong)value.Length);
        Ensure(value.Length);
        value.CopyTo(_buffer.AsSpan(_length));
        _length += value.Length;
    }

    /// <summary>A packed repeated int32/int64 field.</summary>
    public void PackedInt64(int field, ReadOnlySpan<long> values)
    {
        if (values.IsEmpty)
        {
            return;
        }
        var start = BeginMessage(field);
        foreach (var value in values)
        {
            RawVarint(unchecked((ulong)value));
        }
        EndMessage(start);
    }

    /// <summary>A packed repeated fixed64 field.</summary>
    public void PackedFixed64(int field, ReadOnlySpan<ulong> values)
    {
        if (values.IsEmpty)
        {
            return;
        }
        Tag(field, WireLengthDelimited);
        RawVarint((ulong)(values.Length * 8));
        Ensure(values.Length * 8);
        foreach (var value in values)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(_buffer.AsSpan(_length), value);
            _length += 8;
        }
    }

    /// <summary>
    /// Starts a length-delimited field (a nested message or packed list). Always writes the
    /// field, even when it ends up empty: an empty message at a table's index 0 is meaningful.
    /// </summary>
    public int BeginMessage(int field)
    {
        Tag(field, WireLengthDelimited);
        return _length;
    }

    /// <summary>Inserts the length prefix for the field <see cref="BeginMessage"/> started.</summary>
    public void EndMessage(int start)
    {
        var bodyLength = _length - start;
        var prefixLength = VarintSize((ulong)bodyLength);
        Ensure(prefixLength);
        Buffer.BlockCopy(_buffer, start, _buffer, start + prefixLength, bodyLength);
        var position = start;
        WriteVarintAt(ref position, (ulong)bodyLength);
        _length += prefixLength;
    }

    private void Tag(int field, int wireType) => RawVarint((ulong)((field << 3) | wireType));

    private void RawVarint(ulong value)
    {
        Ensure(10);
        WriteVarintAt(ref _length, value);
    }

    private void WriteVarintAt(ref int position, ulong value)
    {
        while (value >= 0x80)
        {
            _buffer[position++] = (byte)(value | 0x80);
            value >>= 7;
        }
        _buffer[position++] = (byte)value;
    }

    private static int VarintSize(ulong value)
    {
        var size = 1;
        while (value >= 0x80)
        {
            value >>= 7;
            size++;
        }
        return size;
    }

    private void Ensure(int extra)
    {
        if (_length + extra <= _buffer.Length)
        {
            return;
        }
        var size = _buffer.Length * 2;
        while (size < _length + extra)
        {
            size *= 2;
        }
        Array.Resize(ref _buffer, size);
    }
}
