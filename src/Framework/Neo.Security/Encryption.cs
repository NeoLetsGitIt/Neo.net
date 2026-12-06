using System.Security.Cryptography;
using System.Text;

namespace Neo.Security;

/// <summary>개인정보 등 민감 데이터의 양방향 암호화.</summary>
public interface IDataEncryptor
{
    string Encrypt(string plainText);

    string Decrypt(string cipherText);

    byte[] Encrypt(ReadOnlySpan<byte> plain);

    byte[] Decrypt(ReadOnlySpan<byte> cipher);
}

public sealed class EncryptionOptions
{
    /// <summary>32바이트(256비트) 키의 Base64. 반드시 설정/비밀 저장소(Key Vault 등)에서 주입할 것.</summary>
    public string Key { get; set; } = string.Empty;

    public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}

/// <summary>AES-256-GCM 인증 암호화. 출력 형식: nonce(12) | tag(16) | ciphertext</summary>
public sealed class AesGcmEncryptor : IDataEncryptor
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _key;

    public AesGcmEncryptor(EncryptionOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Key))
            throw new InvalidOperationException("EncryptionOptions.Key 가 설정되지 않았습니다. EncryptionOptions.GenerateKey() 로 생성하세요.");

        _key = Convert.FromBase64String(options.Key);
        if (_key.Length != 32)
            throw new InvalidOperationException("암호화 키는 32바이트(Base64)여야 합니다.");
    }

    public string Encrypt(string plainText) => Convert.ToBase64String(Encrypt(Encoding.UTF8.GetBytes(plainText)));

    public string Decrypt(string cipherText) => Encoding.UTF8.GetString(Decrypt(Convert.FromBase64String(cipherText)));

    public byte[] Encrypt(ReadOnlySpan<byte> plain)
    {
        var output = new byte[NonceSize + TagSize + plain.Length];
        var nonce = output.AsSpan(0, NonceSize);
        var tag = output.AsSpan(NonceSize, TagSize);
        var cipher = output.AsSpan(NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag);
        return output;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> data)
    {
        if (data.Length < NonceSize + TagSize)
            throw new CryptographicException("암호문 형식이 올바르지 않습니다.");

        var nonce = data[..NonceSize];
        var tag = data.Slice(NonceSize, TagSize);
        var cipher = data[(NonceSize + TagSize)..];
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }
}

/// <summary>보안 난수 기반 토큰/코드 생성.</summary>
public static class SecureRandom
{
    /// <summary>URL 안전 토큰 (기본 32바이트 = 43자).</summary>
    public static string Token(int byteLength = 32)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>숫자 인증 코드 (예: 6자리 SMS 인증번호).</summary>
    public static string NumericCode(int digits = 6)
        => string.Create(digits, digits, static (span, _) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = (char)('0' + RandomNumberGenerator.GetInt32(10));
        });
}
