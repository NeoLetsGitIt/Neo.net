using System.Globalization;
using System.Security.Cryptography;

namespace Neo.Security;

public interface IPasswordHasher
{
    string Hash(string password);

    bool Verify(string password, string hash);

    /// <summary>저장된 해시가 현재 정책(반복 횟수)보다 약하면 true. 로그인 성공 시 재해시하는 데 사용.</summary>
    bool NeedsRehash(string hash);
}

/// <summary>
/// PBKDF2-HMAC-SHA256 비밀번호 해시. 형식: "PBKDF2-SHA256$반복횟수$salt(Base64)$hash(Base64)"
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const string Prefix = "PBKDF2-SHA256";
    private const int SaltSize = 16;
    private const int KeySize = 32;

    public Pbkdf2PasswordHasher(int iterations = 210_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 10_000);
        Iterations = iterations;
    }

    public int Iterations { get; }

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return string.Join('$', Prefix, Iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(key));
    }

    public bool Verify(string password, string hash)
    {
        if (password is null || !TryParse(hash, out var iterations, out var salt, out var expected)) return false;
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public bool NeedsRehash(string hash) => !TryParse(hash, out var iterations, out _, out _) || iterations < Iterations;

    private static bool TryParse(string? hash, out int iterations, out byte[] salt, out byte[] key)
    {
        iterations = 0;
        salt = key = Array.Empty<byte>();
        var parts = hash?.Split('$');
        if (parts is not { Length: 4 } || parts[0] != Prefix) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)) return false;

        try
        {
            salt = Convert.FromBase64String(parts[2]);
            key = Convert.FromBase64String(parts[3]);
            return key.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
