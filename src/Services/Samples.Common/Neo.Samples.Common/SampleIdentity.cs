using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Identity;

namespace Neo.Samples.Common;

/// <summary>
/// 회원 테이블(AspNet*)만 담는 DB. 업무 DB(AdventureWorks2017, WideWorldImporters)는 이미 있는 스키마라 건드리지 않고,
/// 회원은 따로 둔다. 두 샘플이 같은 DB 를 쓰므로 한 번 가입하면 양쪽에서 로그인된다.
/// </summary>
/// <remarks>
/// NeoIdentityDbContext 는 자기 어셈블리의 IEntityTypeConfiguration 을 모두 적용한다.
/// 업무 엔터티 매핑과 섞이지 않도록 이 컨텍스트는 업무 코드와 다른 어셈블리(여기)에 둔다.
/// </remarks>
public sealed class SampleIdentityDbContext : NeoIdentityDbContext<NeoUser>
{
    public SampleIdentityDbContext(DbContextOptions<SampleIdentityDbContext> options) : base(options)
    {
    }
}

public sealed class SampleIdentityOptions
{
    public const string SectionName = "Neo:IdentityDatabase";

    public string ConnectionString { get; set; } =
        "Server=.;Database=NeoSamplesIdentity;Trusted_Connection=True;TrustServerCertificate=True";

    /// <summary>없으면 DB 와 회원 테이블을 만든다 (EnsureCreated). 운영에서는 끄고 미리 만들어 둔다.</summary>
    public bool EnsureCreated { get; set; } = true;
}

public static class SampleIdentityExtensions
{
    /// <summary>
    /// 회원 기능을 별도 DB 로 등록한다. 업무 DbContext 는 AddNeoSqlServer 로 따로 등록한다
    /// (범용 저장소 IRepository 는 업무 DbContext 를 쓴다).
    /// </summary>
    public static IServiceCollection AddSampleIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(SampleIdentityOptions.SectionName).Get<SampleIdentityOptions>() ?? new SampleIdentityOptions();
        services.AddSingleton(options);
        services.AddDbContext<SampleIdentityDbContext>(o => o.UseSqlServer(options.ConnectionString));
        services.AddNeoIdentity<NeoUser, SampleIdentityDbContext>(configuration);
        return services;
    }

    public static async Task InitializeSampleIdentityAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        if (services.GetRequiredService<SampleIdentityOptions>().EnsureCreated)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SampleIdentityDbContext>().Database.EnsureCreatedAsync(cancellationToken);
        }

        await services.EnsureRolesAsync("Admin");
    }
}
