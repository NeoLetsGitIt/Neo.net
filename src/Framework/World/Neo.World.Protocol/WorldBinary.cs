using System;
using System.Buffers.Binary;
using System.Text;

namespace Neo.World.Protocol;

/// <summary>
/// 본문 쓰기 (리틀 엔디언, 할당 없음). 생성된 메시지의 <c>Write</c> 가 부른다.
/// 크기는 쓰기 전에 <c>GetSize()</c> 로 정확히 계산하므로 공간이 모자라면 버그다 → <see cref="WorldProtocolException"/>.
/// </summary>
public ref struct WorldWriter
{
    private readonly Span<byte> _buffer;
    private int _position;

    public WorldWriter(Span<byte> buffer)
    {
        _buffer = buffer;
        _position = 0;
    }

    /// <summary>지금까지 쓴 바이트 수.</summary>
    public readonly int Position => _position;

    /// <summary>쓴 부분.</summary>
    public readonly ReadOnlySpan<byte> Written => _buffer.Slice(0, _position);

    public void WriteU8(byte value) => Take(1)[0] = value;

    public void WriteBool(bool value) => Take(1)[0] = value ? (byte)1 : (byte)0;

    public void WriteU16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), value);

    /// <summary>양자화한 16비트 값 (좌표 등). 변환은 <see cref="Q16"/>.</summary>
    public void WriteQ16(ushort value) => WriteU16(value);

    public void WriteU32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), value);

    public void WriteI32(int value) => BinaryPrimitives.WriteInt32LittleEndian(Take(4), value);

    /// <summary>부호 없는 LEB128 (1~5바이트). 작은 ID · 개수에 쓴다.</summary>
    public void WriteVarUInt(uint value)
    {
        while (value >= 0x80)
        {
            Take(1)[0] = (byte)(value | 0x80);
            value >>= 7;
        }

        Take(1)[0] = (byte)value;
    }

    /// <summary>바이트 수(varint) + UTF-8.</summary>
    public void WriteString(string? value)
    {
        value ??= string.Empty;
        var count = WorldEncoding.Utf8.GetByteCount(value);
        WriteVarUInt((uint)count);
        var written = WorldEncoding.Utf8.GetBytes(value.AsSpan(), Take(count));
        if (written != count)
        {
            throw new WorldProtocolException("문자열 인코딩 크기가 다릅니다.");
        }
    }

    /// <summary>원시 바이트를 그대로 쓴다.</summary>
    public void WriteBytes(ReadOnlySpan<byte> value) => value.CopyTo(Take(value.Length));

    private Span<byte> Take(int count)
    {
        if (_position + count > _buffer.Length)
        {
            throw new WorldProtocolException($"쓰기 공간이 모자랍니다 (위치 {_position}, 필요 {count}, 크기 {_buffer.Length}).");
        }

        var span = _buffer.Slice(_position, count);
        _position += count;
        return span;
    }
}

/// <summary>
/// 본문 읽기 (리틀 엔디언). 문자열 말고는 할당이 없다. 본문이 모자라거나 값이 잘못되면 <see cref="WorldProtocolException"/>.
/// </summary>
public ref struct WorldReader
{
    private readonly ReadOnlySpan<byte> _buffer;
    private int _position;

    public WorldReader(ReadOnlySpan<byte> buffer)
    {
        _buffer = buffer;
        _position = 0;
    }

    /// <summary>읽은 바이트 수.</summary>
    public readonly int Position => _position;

    /// <summary>남은 바이트 수.</summary>
    public readonly int Remaining => _buffer.Length - _position;

    public byte ReadU8() => Take(1)[0];

    public bool ReadBool() => Take(1)[0] switch
    {
        0 => false,
        1 => true,
        var b => throw new WorldProtocolException($"bool 값이 0/1 이 아닙니다 ({b})."),
    };

    public ushort ReadU16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    public ushort ReadQ16() => ReadU16();

    public uint ReadU32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    public int ReadI32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    public uint ReadVarUInt()
    {
        uint result = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var b = Take(1)[0];
            if (shift == 28 && b > 0x0F)
            {
                throw new WorldProtocolException("varint 가 32비트를 넘습니다.");
            }

            result |= (uint)(b & 0x7F) << shift;
            if (b < 0x80)
            {
                return result;
            }
        }

        throw new WorldProtocolException("varint 가 5바이트를 넘습니다.");
    }

    /// <summary>목록 개수. 남은 바이트보다 많으면 잘못된 본문 (항목은 최소 1바이트로 본다 — 큰 개수로 메모리를 잡게 하는 공격 방지).</summary>
    public int ReadCount()
    {
        var count = ReadVarUInt();
        if (count > (uint)Remaining)
        {
            throw new WorldProtocolException($"목록 개수 {count} 가 남은 본문 {Remaining}바이트보다 큽니다.");
        }

        return (int)count;
    }

    public string ReadString()
    {
        var count = ReadVarUInt();
        if (count > (uint)Remaining)
        {
            throw new WorldProtocolException($"문자열 길이 {count} 가 남은 본문 {Remaining}바이트보다 큽니다.");
        }

        if (count == 0)
        {
            return string.Empty;
        }

        try
        {
            return WorldEncoding.Utf8.GetString(Take((int)count));
        }
        catch (DecoderFallbackException)
        {
            throw new WorldProtocolException("문자열이 올바른 UTF-8 이 아닙니다.");
        }
    }

    public ReadOnlySpan<byte> ReadBytes(int count) => Take(count);

    /// <summary>본문을 다 읽었는지 확인한다 (남은 바이트가 있으면 잘못된 본문).</summary>
    public readonly void EnsureEnd()
    {
        if (Remaining != 0)
        {
            throw new WorldProtocolException($"본문 끝에 읽지 않은 {Remaining}바이트가 있습니다.");
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _position + count > _buffer.Length)
        {
            throw new WorldProtocolException($"본문이 짧습니다 (위치 {_position}, 필요 {count}, 크기 {_buffer.Length}).");
        }

        var span = _buffer.Slice(_position, count);
        _position += count;
        return span;
    }
}

/// <summary>크기 계산 도우미 (생성된 <c>GetSize()</c> 가 쓴다).</summary>
public static class WorldEncoding
{
    /// <summary>BOM 없음, 잘못된 바이트는 예외.</summary>
    public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static int VarUIntSize(uint value) => value switch
    {
        < 1u << 7 => 1,
        < 1u << 14 => 2,
        < 1u << 21 => 3,
        < 1u << 28 => 4,
        _ => 5,
    };

    public static int StringSize(string? value)
    {
        var count = value is null ? 0 : Utf8.GetByteCount(value);
        return VarUIntSize((uint)count) + count;
    }
}

/// <summary>
/// 16비트 양자화: 범위 [min, max] 를 0~65535 로 나눈다. 존 크기를 범위로 쓰면 1km 존에서 약 1.5cm 단위.
/// 프로토콜에는 정수(ushort)만 실린다 — 변환은 각 언어에서 하고, 바이트는 언어와 상관없이 같다.
/// </summary>
public static class Q16
{
    public static ushort Encode(float value, float min, float max)
    {
        if (!(max > min))
        {
            throw new ArgumentException("max 가 min 보다 커야 합니다.");
        }

        var t = (value - min) / (max - min);
        if (t <= 0f || float.IsNaN(t))
        {
            return 0;
        }

        return t >= 1f ? ushort.MaxValue : (ushort)Math.Round(t * ushort.MaxValue, MidpointRounding.AwayFromZero);
    }

    public static float Decode(ushort value, float min, float max) => min + (value / (float)ushort.MaxValue) * (max - min);
}
