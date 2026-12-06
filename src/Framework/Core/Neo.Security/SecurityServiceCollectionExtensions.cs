using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Neo.Security;

public static class SecurityServiceCollectionExtensions
{
    /// <summary>비밀번호 해시와 (키가 주어지면) 데이터 암호화를 등록한다.</summary>
    public static IServiceCollection AddNeoSecurity(this IServiceCollection services, Action<EncryptionOptions>? configureEncryption = null)
    {
        services.TryAddSingleton<IPasswordHasher>(_ => new Pbkdf2PasswordHasher());

        if (configureEncryption is not null)
        {
            var options = new EncryptionOptions();
            configureEncryption(options);
            services.TryAddSingleton<IDataEncryptor>(_ => new AesGcmEncryptor(options));
        }

        return services;
    }
}
