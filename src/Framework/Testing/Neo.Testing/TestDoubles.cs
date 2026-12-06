using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.Core.Abstractions;
using Neo.Core.DependencyInjection;

namespace Neo.Testing;

/// <summary>시간을 고정하거나 앞당길 수 있는 테스트용 시계.</summary>
public sealed class FakeClock : IClock
{
    public FakeClock(DateTime? utcNow = null)
    {
        UtcNow = utcNow ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    public DateTime UtcNow { get; set; }

    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

public sealed class TestCurrentUser : ICurrentUser
{
    public TestCurrentUser(string? userId = "test-user", string? userName = "tester", params string[] roles)
    {
        UserId = userId;
        UserName = userName;
        Roles = roles;
    }

    public bool IsAuthenticated => UserId is not null;
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    public IReadOnlyCollection<string> Roles { get; set; }
    public bool IsInRole(string role) => Roles.Contains(role);
}

/// <summary>테스트용 DI 컨테이너를 만든다 (FakeClock, TestCurrentUser, NullLogger 기본 등록).</summary>
public static class TestServices
{
    public static ServiceProvider Build(Action<IServiceCollection> configure, FakeClock? clock = null, ICurrentUser? user = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IClock>(clock ?? new FakeClock());
        services.AddScoped<ICurrentUser>(_ => user ?? new TestCurrentUser());
        services.TryAddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.TryAdd(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(NullLogger<>)));
        services.AddNeoCore();
        configure(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}
