using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Neo.Data.EntityFramework;

/// <summary>마이그레이션 점검 도구 (DB 연결 없이 동작).</summary>
public static class MigrationDiagnostics
{
    /// <summary>
    /// 현재 엔터티 모델과 마지막 마이그레이션 스냅샷의 차이. 비어 있지 않으면
    /// 엔터티를 바꾸고 `dotnet ef migrations add` 를 하지 않은 것이다 (테스트/CI 에서 검사).
    /// </summary>
    public static IReadOnlyList<MigrationOperation> GetPendingModelChanges(this DbContext context)
    {
        var snapshotModel = context.GetService<IMigrationsAssembly>().ModelSnapshot?.Model;
        if (snapshotModel is IMutableModel mutable)
            snapshotModel = mutable.FinalizeModel();
        if (snapshotModel is not null)
            snapshotModel = context.GetService<IModelRuntimeInitializer>().Initialize(snapshotModel);

        var designModel = context.GetService<IDesignTimeModel>().Model;
        return context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshotModel?.GetRelationalModel(), designModel.GetRelationalModel());
    }

    /// <summary>운영 배포용 멱등(idempotent) SQL 스크립트를 만든다 (DBA 검토 후 적용하는 방식).</summary>
    public static string GenerateIdempotentScript(this DbContext context)
        => context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
}
