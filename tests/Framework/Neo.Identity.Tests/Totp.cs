using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Neo.Identity.Tests;

/// <summary>인증 앱과 같은 방식(RFC 6238: HMAC-SHA1, 30초, 6자리)으로 코드를 만든다 — 2단계 인증 테스트용.</summary>
internal static class Totp
{
    public static string Code(string sharedKey, DateTimeOffset? now = null)
    {
        var key = Base32Decode(sharedKey.Replace(" ", string.Empty).ToUpperInvariant());
        var step = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;

        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter);

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in input.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        return bytes.ToArray();
    }
}
