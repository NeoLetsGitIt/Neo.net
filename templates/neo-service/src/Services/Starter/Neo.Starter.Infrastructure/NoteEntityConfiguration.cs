using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Neo.Starter.Infrastructure;

/// <summary>
/// 생성 EF 구성(Generated/NoteEntity.g.cs)의 손코드 확장 — XML 로 쓸 수 없는 것 (CHECK 제약 · 계산 컬럼 · 엔진별 타입 · collation, NEO2022).
/// 생성 Configure 의 마지막에 불린다. 바꾼 뒤에는 ./scripts/add-migration.ps1 -Service Starter -Name &lt;이름&gt; (docs/ENTITY_CODEGEN.md §11.5).
/// </summary>
internal sealed partial class NoteEntityConfiguration
{
    partial void ConfigureCustom(EntityTypeBuilder<NoteEntity> b)
    {
        // 예: 제목이 공백만이면 안 된다 — 엔진마다 SQL 식이 다르다 (SqliteMemory 테스트도 같은 모델을 쓴다).
        // using Microsoft.EntityFrameworkCore; using Neo.Data; using Neo.Data.EntityFramework; 를 더한다
        // var titleNotBlank = NeoModelConventions.CurrentProvider switch
        // {
        //     DbProvider.SqlServer => "LEN([title]) > 0",
        //     DbProvider.PostgreSql => "btrim(title) <> ''",
        //     DbProvider.MySql or DbProvider.MariaDb => "CHAR_LENGTH(TRIM(title)) > 0",
        //     _ => "length(trim(title)) > 0",   // SqliteMemory
        // };
        // b.ToTable(t => t.HasCheckConstraint("CK_Note_title_not_blank", titleNotBlank));
    }
}
