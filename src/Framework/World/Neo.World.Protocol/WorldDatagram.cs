using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Neo.World.Protocol;

/// <summary>
/// UDP 이동 채널의 데이터그램 (docs/MMORPG_SERVER_DESIGN.md §4.3). 비신뢰 — 잃거나 순서가 바뀔 수 있다:
/// <code>[u8 방향][u32 채널][u32 순번][u32 확인][u32 확인 비트][u32 신뢰 틱][프레임 …][8바이트 서명]</code>
/// 확인 = 받은 가장 큰 순번, 확인 비트 i = (확인 − 1 − i) 도 받았다. 신뢰 틱 = 클라이언트가 TCP 로 받아 적용한 마지막 AoiUpdate 의 틱 (서버 → 클라이언트는 0).
/// 프레임은 TCP 와 같다 (<see cref="WorldFrame"/>). 서명은 앞의 모든 바이트의 HMAC-SHA256 앞 8바이트 — 내용은 암호화하지 않는다.
/// </summary>
public static class WorldDatagram
{
    public const int HeaderSize = 21;
    public const int TagSize = 8;

    /// <summary>프레임을 뺀 크기.</summary>
    public const int Overhead = HeaderSize + TagSize;

    /// <summary>데이터그램 최대 크기 — 흔한 경로 MTU(1280 이상)에서 조각나지 않게.</summary>
    public const int MaxSize = 1200;

    public const int KeySize = 32;

    /// <summary>클라이언트 → 서버. 방향도 서명에 들어가 서버가 보낸 것을 되돌려 보낼 수 없다.</summary>
    public const byte ToServer = 0xC1;

    /// <summary>서버 → 클라이언트.</summary>
    public const byte ToClient = 0xC2;

    public static void WriteHeader(Span<byte> datagram, in WorldDatagramHeader header)
    {
        datagram[0] = header.Direction;
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.Slice(1), header.ChannelId);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.Slice(5), header.Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.Slice(9), header.Ack);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.Slice(13), header.AckBits);
        BinaryPrimitives.WriteUInt32LittleEndian(datagram.Slice(17), header.ReliableTick);
    }

    /// <summary>머리를 읽는다 (서명은 확인하지 않는다). 너무 짧거나 방향이 다르면 false.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> datagram, byte direction, out WorldDatagramHeader header)
    {
        header = default;
        if (datagram.Length < Overhead || datagram[0] != direction)
        {
            return false;
        }

        header = new WorldDatagramHeader
        {
            Direction = direction,
            ChannelId = BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(1)),
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(5)),
            Ack = BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(9)),
            AckBits = BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(13)),
            ReliableTick = BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(17)),
        };
        return true;
    }

    /// <summary>프레임 부분.</summary>
    public static ReadOnlySpan<byte> Frames(ReadOnlySpan<byte> datagram) => datagram.Slice(HeaderSize, datagram.Length - Overhead);
}

/// <summary>데이터그램 머리.</summary>
public struct WorldDatagramHeader
{
    public byte Direction;
    public uint ChannelId;
    public uint Sequence;
    public uint Ack;
    public uint AckBits;
    public uint ReliableTick;
}

/// <summary>데이터그램 서명. 스레드 안전하지 않다 — 보내기 · 받기에 따로 하나씩 둔다.</summary>
public sealed class WorldDatagramSigner : IDisposable
{
    private readonly HMACSHA256 _hmac;
    private readonly byte[] _hash = new byte[32];

    public WorldDatagramSigner(byte[] key) => _hmac = new HMACSHA256(key);

    /// <summary>마지막 8바이트에 서명을 쓴다.</summary>
    public void Sign(Span<byte> datagram)
    {
        var length = datagram.Length - WorldDatagram.TagSize;
        Compute(datagram.Slice(0, length));
        _hash.AsSpan(0, WorldDatagram.TagSize).CopyTo(datagram.Slice(length));
    }

    public bool Verify(ReadOnlySpan<byte> datagram)
    {
        var length = datagram.Length - WorldDatagram.TagSize;
        if (length < WorldDatagram.HeaderSize)
        {
            return false;
        }

        Compute(datagram.Slice(0, length));
        return CryptographicOperations.FixedTimeEquals(_hash.AsSpan(0, WorldDatagram.TagSize), datagram.Slice(length));
    }

    private void Compute(ReadOnlySpan<byte> data)
    {
        if (!_hmac.TryComputeHash(data, _hash, out _))
        {
            throw new CryptographicException("HMAC 을 계산하지 못했습니다.");
        }
    }

    public void Dispose() => _hmac.Dispose();
}

/// <summary>받은 순번 창: 가장 큰 순번과 그 앞 32개. 같은 순번을 두 번 받지 않고(재전송 공격 · 중복), 그대로 확인 필드가 된다.</summary>
public struct WorldDatagramWindow
{
    /// <summary>받은 가장 큰 순번 (0 = 아직).</summary>
    public uint Latest;

    /// <summary>비트 i = (Latest − 1 − i) 를 받았다.</summary>
    public uint Bits;

    /// <summary>처음 보는 순번이면 적고 true. 이미 받았거나 창보다 오래됐으면 false.</summary>
    public bool TryAccept(uint sequence)
    {
        if (sequence == 0)
        {
            return false;
        }

        if (sequence > Latest)
        {
            var shift = sequence - Latest;
            Bits = shift > 32 || Latest == 0 ? 0 : (shift == 32 ? 0 : Bits << (int)shift) | (1u << (int)(shift - 1));
            Latest = sequence;
            return true;
        }

        var age = Latest - sequence;
        if (age == 0 || age > 32)
        {
            return false;
        }

        var bit = 1u << (int)(age - 1);
        if ((Bits & bit) != 0)
        {
            return false;
        }

        Bits |= bit;
        return true;
    }

    /// <summary>이 순번을 받았는가 (창보다 오래됐으면 모른다 → false).</summary>
    public readonly bool Contains(uint sequence)
    {
        if (sequence == 0 || sequence > Latest)
        {
            return false;
        }

        var age = Latest - sequence;
        return age == 0 || (age <= 32 && (Bits & (1u << (int)(age - 1))) != 0);
    }
}
