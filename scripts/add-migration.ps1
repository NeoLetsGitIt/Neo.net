<#
.SYNOPSIS
    서비스의 EF 마이그레이션을 4개 엔진(SqlServer · MariaDb · PostgreSql · MySql)에 한 번에 추가하거나 지운다.

.EXAMPLE
    ./scripts/add-migration.ps1 -Service Memos -Name AddNoteTag          # 엔티티 모델이 있으면 먼저 생성 → 엔진마다 migrations add
    ./scripts/add-migration.ps1 -Service Heroes -Name AddHeroPower       # 모델 없는 서비스 (손으로 쓴 EF 엔티티)
    ./scripts/add-migration.ps1 -Service Memos -Name Tune -Engines SqlServer,PostgreSql
    ./scripts/add-migration.ps1 -Service Memos -Name DropNoteTag -AllowDrop   # 모델에서 필드를 지웠을 때 (생성기 --allow-drop)
    ./scripts/add-migration.ps1 -Service Memos -Remove                   # 엔진마다 마지막 마이그레이션 지우기 (DB 에 적용 전)
    ./scripts/add-migration.ps1 -Service Todo -Name AddOwner -OwnerDefault 3f2a…   # 소유자 필드를 더할 때 기존 행을 그 회원 것으로

.NOTES
    저장소 루트 기준 src/Services/<Service>/Neo.<Service>.Migrations.<엔진> 프로젝트를 쓴다 (neo-service 템플릿 구조).
    model/<Service>/neo-codegen.json 이 있으면 먼저 생성한다 (docs/ENTITY_CODEGEN.md §11.5) —
      Neo.net 저장소는 tools/Neo.CodeGen 소스, 그 밖은 dotnet-tools.json 의 도구 neo-codegen.
    바뀐 것이 없어 모든 엔진의 마이그레이션이 비면 만든 파일을 지우고 멈춘다 (-AllowEmpty 면 남긴다 — 손으로 SQL 을 넣을 때).
    DB 에 접속하지 않는다 (마이그레이션 생성은 각 프로젝트의 DesignTimeDbContextFactory 로 모델만 비교한다).
    이미 행이 있는 테이블에 소유자 필드(owner="true")를 더하면 기존 행의 소유자가 빈 문자열이 되어 아무에게도 보이지 않는다 —
      알려 주고, -OwnerDefault <회원 ID> 면 엔진마다 그 행을 그 회원 것으로 바꾸는 UPDATE 를 마이그레이션에 넣는다.
#>
[CmdletBinding(DefaultParameterSetName = 'Add')]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Z][A-Za-z0-9]+$')][string]$Service,
    [Parameter(Mandatory, ParameterSetName = 'Add')][ValidatePattern('^[A-Za-z][A-Za-z0-9_]*$')][string]$Name,
    [ValidateSet('SqlServer', 'MariaDb', 'PostgreSql', 'MySql')][string[]]$Engines = @('SqlServer', 'MariaDb', 'PostgreSql', 'MySql'),
    [Parameter(ParameterSetName = 'Add')][switch]$SkipGenerate,
    # 필드 · 엔티티 삭제를 허용한다 (생성기 --allow-drop, ENTITY_CODEGEN.md — 컬럼과 데이터가 사라지는 마이그레이션이 된다)
    [Parameter(ParameterSetName = 'Add')][switch]$AllowDrop,
    [Parameter(ParameterSetName = 'Add')][switch]$AllowEmpty,
    # 소유자 필드를 더할 때 기존 행에 넣을 회원 ID (AspNetUsers.Id)
    [Parameter(ParameterSetName = 'Add')][ValidatePattern('^[A-Za-z0-9._@-]+$')][string]$OwnerDefault,
    [Parameter(Mandatory, ParameterSetName = 'Remove')][switch]$Remove
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root

function Invoke-Step([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    # dotnet 은 경고를 stderr 로 쓰므로 종료 코드로만 실패를 판단한다.
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$title 실패 (exit $LASTEXITCODE)" }
}

$serviceDir = "src/Services/$Service"
if (-not (Test-Path $serviceDir)) { throw "$serviceDir 이 없습니다." }
$projects = [ordered]@{}
foreach ($engine in $Engines) {
    $project = "$serviceDir/Neo.$Service.Migrations.$engine"
    if (-not (Test-Path "$project/Neo.$Service.Migrations.$engine.csproj")) { throw "$project 프로젝트가 없습니다." }
    $projects[$engine] = $project
}

if ($Remove) {
    # 'dotnet ef migrations remove' 는 적용 여부를 보려고 각 엔진의 설계 시 DB 에 접속한다 (MariaDb · MySql 은 자격 증명이 없어 실패).
    # 그래서 파일만으로 되돌린다: 마지막 마이그레이션 두 파일을 지우고, 스냅숏의 모델을 바로 앞 마이그레이션의 대상 모델(BuildTargetModel)로 바꾼다
    # — EF 가 만드는 스냅숏 본문과 같다. DB 에 이미 적용한 마이그레이션이면 먼저 DB 를 되돌려야 한다 (dotnet ef database update <앞 마이그레이션>).
    $modelBody = '(?s)(void\s+Build(?:Target)?Model\s*\(\s*ModelBuilder\s+modelBuilder\s*\)\s*\{)(.*)(\r?\n {8}\}\s*\}\s*\}\s*)$'
    foreach ($engine in $projects.Keys) {
        $dir = Join-Path $root (Join-Path $projects[$engine] 'Migrations')   # [IO.File] 은 PowerShell 위치가 아니라 프로세스 현재 폴더 기준
        $migrations = @(Get-ChildItem $dir -Filter *.cs -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d{14}_\w+\.cs$' } | Sort-Object Name)
        if (-not $migrations) { Write-Warning "${engine}: 지울 마이그레이션이 없습니다."; continue }
        $last = $migrations[-1]
        $snapshot = Get-ChildItem $dir -Filter *ModelSnapshot.cs | Select-Object -First 1
        if (-not $snapshot) { throw "${engine}: $dir 에 모델 스냅숏이 없습니다." }

        if ($migrations.Count -gt 1) {
            $previous = Join-Path $dir "$($migrations[-2].BaseName).Designer.cs"
            $source = [regex]::Match([IO.File]::ReadAllText($previous), $modelBody)
            $text = [IO.File]::ReadAllText($snapshot.FullName)
            $target = [regex]::Match($text, $modelBody)
            if (-not $source.Success -or -not $target.Success) { throw "${engine}: 스냅숏 또는 $previous 의 모양이 예상과 다릅니다 — dotnet ef migrations remove 로 지우세요." }
            $body = $target.Groups[2]
            $text = $text.Substring(0, $body.Index) + $source.Groups[2].Value + $text.Substring($body.Index + $body.Length)
            [IO.File]::WriteAllText($snapshot.FullName, $text, [Text.UTF8Encoding]::new($true))   # EF 생성 파일은 BOM 이 있다
        }
        else {
            Remove-Item $snapshot.FullName   # 첫 마이그레이션을 지우면 스냅숏도 없다 (EF 와 같음)
        }
        Remove-Item $last.FullName, (Join-Path $dir "$($last.BaseName).Designer.cs") -ErrorAction SilentlyContinue
        Write-Host "  ${engine}: $($last.BaseName) 지움"
    }
    return
}

Invoke-Step 'dotnet tool restore' { dotnet tool restore | Out-Null }

# 1) 엔티티 모델 → 생성 코드 (EF 저장소 모드면 엔티티 구성이 바뀐다)
$modelDir = "model/$Service"
$dropArgs = @(if ($AllowDrop) { '--allow-drop' })
if (-not $SkipGenerate -and (Test-Path "$modelDir/neo-codegen.json")) {
    $codegenProject = 'tools/Neo.CodeGen/Neo.CodeGen.csproj'
    if (Test-Path $codegenProject) {
        Invoke-Step "엔티티 모델 생성: $modelDir" { dotnet run --project $codegenProject -- generate $modelDir @dropArgs }
    }
    else {
        Invoke-Step "엔티티 모델 생성: $modelDir" { dotnet neo-codegen generate $modelDir @dropArgs }
    }
}

# 2) 엔진마다 migrations add — 만든 파일과 원래 스냅숏을 기억해 두고, 전부 비면 되돌린다
$created = [ordered]@{}
$snapshots = @{}
try {
    foreach ($engine in $projects.Keys) {
        $migrations = Join-Path $projects[$engine] 'Migrations'
        $before = @(Get-ChildItem $migrations -Filter *.cs -ErrorAction SilentlyContinue | ForEach-Object FullName)
        Get-ChildItem $migrations -Filter *ModelSnapshot.cs -ErrorAction SilentlyContinue | ForEach-Object { $snapshots[$_.FullName] = [IO.File]::ReadAllBytes($_.FullName) }

        Invoke-Step "마이그레이션 추가: $engine ($Name)" { dotnet ef migrations add $Name --project $projects[$engine] | Out-Null }
        $created[$engine] = @(Get-ChildItem $migrations -Filter *.cs | Where-Object { $before -notcontains $_.FullName -and $_.Name -notlike '*ModelSnapshot.cs' })
    }
}
catch {
    Write-Warning "실패한 엔진 전까지 만든 마이그레이션은 남아 있습니다. 정리: ./scripts/add-migration.ps1 -Service $Service -Remove -Engines $(@($created.Keys) -join ',')"
    throw
}

# 3) 빈 마이그레이션 검사 (Up 이 비어 있음 = 모델이 바뀌지 않았다)
$emptyUp = 'void\s+Up\s*\(\s*MigrationBuilder\s+migrationBuilder\s*\)\s*\{\s*\}'
$empty = @($created.Keys | Where-Object {
    $main = $created[$_] | Where-Object { $_.Name -notlike '*.Designer.cs' } | Select-Object -First 1
    $main -and ((Get-Content $main.FullName -Raw) -match $emptyUp)
})

if ($empty.Count -eq $created.Count -and -not $AllowEmpty) {
    foreach ($files in $created.Values) { $files | Remove-Item -Force }
    foreach ($path in $snapshots.Keys) { [IO.File]::WriteAllBytes($path, $snapshots[$path]) }
    throw "바뀐 모델이 없어 마이그레이션이 비었습니다 — 만든 파일을 지웠습니다. 엔티티(또는 model/$Service 의 XML)를 고쳤는지 확인하세요. 손으로 SQL 을 넣을 빈 마이그레이션이면 -AllowEmpty."
}

# 4) 소유자 필드 추가: 기존 행은 빈 소유자('')가 된다 → 알리거나 (-OwnerDefault) UPDATE 를 넣는다
$ownerFields = @(Get-ChildItem $modelDir -Filter *.entity.xml -ErrorAction SilentlyContinue | ForEach-Object {
    foreach ($m in [regex]::Matches([IO.File]::ReadAllText($_.FullName), '<Field\b[^>]*>')) {
        if ($m.Value -match '\bowner="true"' -and $m.Value -match '\bname="([a-z][a-z0-9_]*)"') { $Matches[1] }
    }
} | Select-Object -Unique)
$ownerAdded = [Collections.Generic.List[string]]::new()
foreach ($engine in $created.Keys) {
    $main = $created[$engine] | Where-Object { $_.Name -notlike '*.Designer.cs' } | Select-Object -First 1
    if (-not $main -or $ownerFields.Count -eq 0) { continue }
    $text = [IO.File]::ReadAllText($main.FullName)
    $changed = $text
    foreach ($field in $ownerFields) {
        $pattern = "(?s)( +)migrationBuilder\.AddColumn<string>\(\s*name: ""$field"",\s*table: ""([^""]+)""(?:(?!\);).)*?defaultValue: """"\);"
        $changed = [regex]::Replace($changed, $pattern, {
            param($m)
            $table = $m.Groups[2].Value
            if (-not $ownerAdded.Contains("$table.$field")) { $ownerAdded.Add("$table.$field") }
            if (-not $OwnerDefault) { return $m.Value }
            $indent = $m.Groups[1].Value
            $sql = switch ($engine) {
                'SqlServer' { "UPDATE [$table] SET [$field] = N'$OwnerDefault' WHERE [$field] = N''" }
                'PostgreSql' { "UPDATE \""$table\"" SET \""$field\"" = '$OwnerDefault' WHERE \""$field\"" = ''" }
                default { "UPDATE ``$table`` SET ``$field`` = '$OwnerDefault' WHERE ``$field`` = ''" }
            }
            "$($m.Value)`n`n$indent// 기존 행의 소유자 (add-migration.ps1 -OwnerDefault)`n${indent}migrationBuilder.Sql(""$sql"");"
        })
    }
    if ($changed -ne $text) { [IO.File]::WriteAllText($main.FullName, $changed, [Text.UTF8Encoding]::new($true)) }
}
if ($ownerAdded.Count -gt 0) {
    Write-Host ''
    if ($OwnerDefault) {
        Write-Host "소유자 필드를 더했습니다 — 기존 행을 회원 $OwnerDefault 의 것으로 바꾸는 UPDATE 를 넣었습니다: $($ownerAdded -join ', ')" -ForegroundColor Yellow
    }
    else {
        Write-Host "주의: 소유자 필드를 더했습니다 ($($ownerAdded -join ', ')). 이미 행이 있으면 그 행의 소유자가 빈 문자열('')이 되어 아무에게도 보이지 않습니다." -ForegroundColor Yellow
        Write-Host "  기존 행을 한 회원에게 주려면: ./scripts/add-migration.ps1 -Service $Service -Remove 뒤 -Name $Name -OwnerDefault <회원 ID> 로 다시 만드세요 (빈 테이블이면 그대로 두어도 됩니다)." -ForegroundColor Yellow
    }
}

Write-Host ''
foreach ($engine in $created.Keys) {
    $note =if ($empty -contains $engine) { '  (비어 있음 — 이 엔진은 바뀐 것이 없다)' } else { '' }
    foreach ($file in $created[$engine]) { Write-Host "  $($file.FullName.Substring($root.Length + 1))$note" }
}
Write-Host ''
Write-Host "완료: $Service 마이그레이션 '$Name' ($($created.Count)개 엔진). 생성된 코드를 검토한 뒤 커밋하세요." -ForegroundColor Green
