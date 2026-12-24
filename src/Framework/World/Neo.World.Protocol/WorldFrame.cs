using System;
using System.Buffers;
using System.Buffers.Binary;

namespace Neo.World.Protocol;

/// <summary>
/// 프레임: <c>[u16 길이][u16 메시지 ID][본문 …]</c>, 모든 정수는 <b>리틀 엔디언</b>.
/// 길이 = 메시지 ID(2바이트) + 본문 바이트 수 → 최대 65535 (본문 최대 65533바이트). 큰 데이터는 게이트웨이 HTTP 로 받는다.
/// TCP 에서는 프레임이 이어 붙어 흐르고, WebSocket 에서는 바이너리 메시지 하나에 프레임이 하나 이상 통째로 들어간다.
/// </summary>
public static class WorldFrame
{
    /// <summary>길이(2) + 메시지 ID(2).</summary>
    public const int HeaderSize = 4;

    /// <summary>길이 필드의 최댓값 (메시지 ID + 본문).</summary>
    public const int MaxLength = ushort.MaxValue;

    /// <summary>본문 최대 크기.</summary>
    public const int MaxBodySize = MaxLength - 2;

    /// <summary>메시지 하나를 프레임으로 <paramref name="destination"/> 에 쓴다. 쓴 바이트 수를 돌려준다.</summary>
    public static int Write<T>(Span<byte> destination, T message) where T : IWorldMessage
    {
        var body = message.GetSize();
        if (body > MaxBodySize)
        {
            throw new WorldProtocolException($"메시지 {message.MessageId:X4} 본문이 {body}바이트로 최대 {MaxBodySize}바이트를 넘습니다.");
        }

        var total = HeaderSize + body;
        if (destination.Length < total)
        {
            throw new WorldProtocolException($"버퍼가 작습니다 (필요 {total}, 있음 {destination.Length}).");
        }

        WriteHeader(destination, message.MessageId, body);
        var writer = new WorldWriter(destination.Slice(HeaderSize, body));
        message.Write(ref writer);
        if (writer.Position != body)
        {
            throw new WorldProtocolException($"메시지 {message.MessageId:X4}: GetSize()={body} 와 실제 쓴 크기 {writer.Position} 가 다릅니다.");
        }

        return total;
    }

    /// <summary>메시지 하나의 프레임을 새 배열로 (클라이언트 · 도구 — 서버의 보내기는 버퍼 풀에 쓴다).</summary>
    public static byte[] ToArray<T>(T message) where T : IWorldMessage
    {
        var frame = new byte[HeaderSize + message.GetSize()];
        Write(frame, message);
        return frame;
    }

    /// <summary>메시지 하나를 프레임으로 <paramref name="output"/> 에 쓴다 (버퍼 풀 · 파이프 — 할당 없음).</summary>
    public static int Write<T>(IBufferWriter<byte> output, T message) where T : IWorldMessage
    {
        var total = HeaderSize + message.GetSize();
        var written = Write(output.GetSpan(total), message);
        output.Advance(written);
        return written;
    }

    /// <summary>이미 직렬화된 본문으로 프레임을 쓴다 (중계 · 에코).</summary>
    public static int WriteRaw(Span<byte> destination, ushort messageId, ReadOnlySpan<byte> body)
    {
        if (body.Length > MaxBodySize)
        {
            throw new WorldProtocolException($"본문이 {body.Length}바이트로 최대 {MaxBodySize}바이트를 넘습니다.");
        }

        WriteHeader(destination, messageId, body.Length);
        body.CopyTo(destination.Slice(HeaderSize));
        return HeaderSize + body.Length;
    }

    /// <summary>헤더 4바이트를 쓴다.</summary>
    public static void WriteHeader(Span<byte> destination, ushort messageId, int bodySize)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(destination, checked((ushort)(bodySize + 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2), messageId);
    }

    /// <summary>
    /// 받은 바이트에서 프레임 하나를 꺼낸다. 성공하면 <paramref name="buffer"/> 를 그 프레임 뒤로 옮긴다.
    /// 아직 다 오지 않았으면 <c>false</c> + <see cref="WorldFrameError.None"/>, 잘못된 프레임이면 <c>false</c> + 오류 (연결을 끊는다).
    /// 길이가 <paramref name="maxLength"/> 를 넘으면 본문이 오기 전에 바로 오류를 낸다.
    /// </summary>
    public static bool TryRead(ref ReadOnlySequence<byte> buffer, int maxLength, out ushort messageId, out ReadOnlySequence<byte> body, out WorldFrameError error)
    {
        messageId = 0;
        body = default;
        error = WorldFrameError.None;
        if (buffer.Length < HeaderSize)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        buffer.Slice(0, HeaderSize).CopyTo(header);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (length < 2)
        {
            error = WorldFrameError.Malformed;
            return false;
        }

        if (length > maxLength)
        {
            error = WorldFrameError.TooLarge;
            return false;
        }

        if (buffer.Length < 2 + length)
        {
            return false;
        }

        messageId = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(2));
        body = buffer.Slice(HeaderSize, length - 2);
        buffer = buffer.Slice(2 + length);
        return true;
    }

    /// <summary>연속된 메모리에서 프레임 하나를 꺼낸다 (클라이언트 · 테스트용).</summary>
    public static bool TryRead(ref ReadOnlySpan<byte> buffer, int maxLength, out ushort messageId, out ReadOnlySpan<byte> body, out WorldFrameError error)
    {
        messageId = 0;
        body = default;
        error = WorldFrameError.None;
        if (buffer.Length < HeaderSize)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
        if (length < 2)
        {
            error = WorldFrameError.Malformed;
            return false;
        }

        if (length > maxLength)
        {
            error = WorldFrameError.TooLarge;
            return false;
        }

        if (buffer.Length < 2 + length)
        {
            return false;
        }

        messageId = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(2));
        body = buffer.Slice(HeaderSize, length - 2);
        buffer = buffer.Slice(2 + length);
        return true;
    }
}

/// <summary>프레임을 읽다 난 오류.</summary>
public enum WorldFrameError
{
    /// <summary>오류 없음 (프레임이 아직 다 오지 않았을 수 있다).</summary>
    None = 0,

    /// <summary>길이가 2보다 작다.</summary>
    Malformed = 1,

    /// <summary>길이가 허용한 최댓값을 넘는다.</summary>
    TooLarge = 2,
}

/// <summary>프로토콜 위반 (잘못된 본문 · 크기 초과). 서버는 이 예외가 나면 연결을 끊는다.</summary>
public sealed class WorldProtocolException : Exception
{
    public WorldProtocolException(string message) : base(message)
    {
    }
}

/// <summary>스키마에서 생성한 메시지 · 구조체가 구현한다. 같은 인스턴스를 다시 읽어 재사용하면 할당이 없다.</summary>
public interface IWorldMessage
{
    /// <summary>메시지 ID (구조체는 0).</summary>
    ushort MessageId { get; }

    /// <summary>본문을 쓸 때의 정확한 바이트 수.</summary>
    int GetSize();

    /// <summary>본문을 쓴다.</summary>
    void Write(ref WorldWriter writer);

    /// <summary>본문을 읽어 이 인스턴스를 채운다 (목록은 비우고 다시 채운다 — 용량을 재사용한다).</summary>
    void Read(ref WorldReader reader);
}
