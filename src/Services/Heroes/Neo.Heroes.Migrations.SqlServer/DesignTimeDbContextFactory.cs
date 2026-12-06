using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Neo.Heroes.Infrastructure.Persistence;

namespace Neo.Heroes.Migrations.SqlServer;

/// <summary>
/// `dotnet ef` 가 마이그레이션을 만들 때 사용하는 팩터리. 마이그레이션 생성에는 DB 연결이 필요 없다.
/// (database update 를 실행할 때만 아래 연결 문자열 또는 --connection 인자의 DB 에 접속한다)
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<HeroesDbContext>
{
    public HeroesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HeroesDbContext>()
            .UseSqlServer("Server=localhost;Database=NeoHeroes;Integrated Security=True;TrustServerCertificate=True", b => b.MigrationsAssembly(typeof(DesignTimeDbContextFactory).Assembly.GetName().Name))
            .Options;
        return new HeroesDbContext(options);
    }
}
