<#
.SYNOPSIS
    배포본(artifacts/)을 올리기 전에 "다른 저장소에서 쓰는 상황"을 그대로 시험한다.

.EXAMPLE
    ./scripts/pack-framework.ps1 -Version 1.2.0
    ./scripts/test-consumer.ps1  -Version 1.2.0

.NOTES
    임시 폴더에서:
      1) artifacts/nuget 의 Neo.Templates 를 설치하고 dotnet new neo-solution 으로 새 저장소를 만든다
      2) nuget.config 의 Neo 피드를 artifacts/nuget 폴더로 바꾼다 (GitHub Packages 대신)
      3) new-service.ps1 로 React+Expo 서비스, Blazor 서비스(-Model: 생성기 도구 neo-codegen, SP 저장소), 웹 없는 서비스(-Model -Data ef: EF 저장소),
         예시 없는 서비스 둘(-NoSample: React+Expo+EF 빈 모델, Blazor+SP 빈 모델)을 만든다 (npm 은 artifacts/npm 묶음 사용)
      4) 마이그레이션 도우미 add-migration.ps1 (EF 서비스: 빈 마이그레이션 막기 · 필드 추가 → 4개 엔진 AddColumn · -Remove 로 되돌리기)
      5) .NET 빌드(경고=오류)·테스트, TS lint·typecheck·test·build
    끝나면 임시 폴더와 설치한 템플릿을 지운다 (-Keep 이면 남긴다).
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifacts = Join-Path $root 'artifacts'
$templatePackage = Join-Path $artifacts "nuget/Neo.Templates.$Version.nupkg"
if (-not (Test-Path $templatePackage)) { throw "$templatePackage 이 없습니다. 먼저 ./scripts/pack-framework.ps1 -Version $Version" }

function Invoke-Step([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$title 실패 (exit $LASTEXITCODE)" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "neo-consumer-$([guid]::NewGuid().ToString('n').Substring(0, 8))"
New-Item -ItemType Directory $work | Out-Null
$repo = Join-Path $work 'Acme'
try {
    Invoke-Step 'Neo.Templates 설치' { dotnet new install $templatePackage --force | Out-Null }
    Invoke-Step 'dotnet new neo-solution' { dotnet new neo-solution -n Acme -o $repo }
    Set-Location $repo

    $nugetConfig = Get-Content nuget.config -Raw
    $feed = [regex]::Match($nugetConfig, 'https://nuget\.pkg\.github\.com/[a-z0-9-]+/index\.json').Value
    if (-not $feed) { throw 'nuget.config 에 GitHub Packages 피드가 없습니다.' }
    [IO.File]::WriteAllText((Join-Path $repo 'nuget.config'), $nugetConfig.Replace($feed, (Join-Path $artifacts 'nuget')))

    $newService = Join-Path $repo 'scripts/new-service.ps1'
    Invoke-Step '서비스: Orders (React + Expo)' { & $newService -Name Orders -Web react -Mobile expo -HttpPort 5310 -HttpsPort 7310 -LocalPackages $artifacts }
    Invoke-Step '서비스: Billing (Blazor + 엔티티 모델)' { & $newService -Name Billing -Web blazor -HttpPort 5311 -HttpsPort 7311 -SkipMigrations -Model -LocalPackages $artifacts }
    Invoke-Step '서비스: Memos (웹 없음 + 엔티티 모델, EF 저장소)' { & $newService -Name Memos -Web none -HttpPort 5312 -HttpsPort 7312 -Model -Data ef -LocalPackages $artifacts }
    Invoke-Step '서비스: Tasks (React + Expo + 빈 엔티티 모델 EF, 예시 없음)' { & $newService -Name Tasks -Web react -Mobile expo -HttpPort 5313 -HttpsPort 7313 -Model -Data ef -NoSample -LocalPackages $artifacts }
    Invoke-Step '서비스: Notices (Blazor + 빈 엔티티 모델 SP, 예시 없음)' { & $newService -Name Notices -Web blazor -HttpPort 5314 -HttpsPort 7314 -SkipMigrations -Model -NoSample -LocalPackages $artifacts }
    Invoke-Step '생성기 도구: 다시 생성해도 같음' {
        foreach ($m in 'Billing', 'Memos', 'Tasks', 'Notices') {
            dotnet neo-codegen generate "model/$m" --check
            if ($LASTEXITCODE -ne 0) { break }
        }
    }
    Invoke-Step '예시 없음: Item · Note 가 없다' {
        $leftovers = Get-ChildItem src/Services/Tasks, src/Services/Notices, tests/Services/Neo.Tasks.Tests, tests/Services/Neo.Notices.Tests, clients/apps/tasks-web, clients/apps/tasks-mobile -Recurse -File -Include *.cs, *.razor, *.tsx, *.ts |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|Migrations)[\\/]' } |
            Select-String -CaseSensitive -List -Pattern '\bItem(s|Dto|Service|Routes)?\b|\bNote(s|Dto|Api|Service)?\b|/api/items'
        if ($leftovers) { throw "예시 코드가 남았습니다: $(($leftovers | ForEach-Object { $_.Path }) -join ', ')" }
    }
    Invoke-Step 'EF 저장소: 초기 마이그레이션에 생성 엔티티 테이블' {
        $missing = Get-ChildItem src/Services/Memos -Directory -Filter 'Neo.Memos.Migrations.*' | Where-Object { -not (Get-ChildItem $_.FullName -Recurse -Filter '*.cs' | Select-String -Pattern 'name: "Note"' -SimpleMatch -Quiet) }
        if ($missing) { throw "Note 테이블이 없는 마이그레이션: $($missing.Name -join ', ')" }
    }
    Invoke-Step '마이그레이션 도우미 (add-migration.ps1): 빈 마이그레이션 막기 · 필드 추가 · -Remove' {
        $addMigration = Join-Path $repo 'scripts/add-migration.ps1'
        $migrationFiles = { @(Get-ChildItem src/Services/Memos -Recurse -Filter '*.cs' | Where-Object { $_.FullName -match '[\\/]Migrations[\\/]' }) }
        $state = { & $migrationFiles | ForEach-Object { "$($_.FullName)|$((Get-FileHash $_.FullName).Hash)" } | Sort-Object }
        $before = & $state

        $blocked = $false
        try { & $addMigration -Service Memos -Name Nothing } catch { $blocked = $true }
        if (-not $blocked) { throw '바뀐 것이 없는데 마이그레이션이 만들어졌습니다.' }
        if (Compare-Object $before (& $state)) { throw '빈 마이그레이션을 막은 뒤 Migrations 폴더가 처음과 다릅니다.' }

        $model = Join-Path $repo 'model/Memos/Memos.entity.xml'
        $original = [IO.File]::ReadAllBytes($model); $xml = [IO.File]::ReadAllText($model)
        $anchor = 'description="동시성 토큰 — API 는 ETag / If-Match" />'
        if (-not $xml.Contains($anchor)) { throw "Memos.entity.xml 에 '$anchor' 가 없습니다 (템플릿이 바뀌었으면 이 단계를 고친다)." }
        [IO.File]::WriteAllText($model, $xml.Replace($anchor, "$anchor`n      <Field id=`"6`" name=`"tag`" type=`"string(20)`" nullable=`"true`" />"), [Text.UTF8Encoding]::new($false))
        & $addMigration -Service Memos -Name AddNoteTag
        foreach ($project in Get-ChildItem src/Services/Memos -Directory -Filter 'Neo.Memos.Migrations.*') {
            $added = Get-ChildItem (Join-Path $project.FullName 'Migrations') -Filter '*_AddNoteTag.cs'
            if (-not $added -or -not (Select-String -Path $added.FullName -Pattern 'AddColumn' -Quiet) -or -not (Select-String -Path $added.FullName -Pattern 'name: "tag"' -SimpleMatch -Quiet)) {
                throw "$($project.Name): AddNoteTag 마이그레이션에 tag 열 추가가 없습니다."
            }
        }

        & $addMigration -Service Memos -Remove
        if (Compare-Object $before (& $state)) { throw '-Remove 뒤 Migrations 폴더(스냅숏 포함)가 추가 전과 다릅니다.' }

        [IO.File]::WriteAllBytes($model, $original)
        dotnet neo-codegen generate model/Memos --allow-drop
        if ($LASTEXITCODE -eq 0) { dotnet neo-codegen generate model/Memos --check }
    }

    Invoke-Step '.NET 빌드 (경고=오류)' { dotnet build Acme.sln -c Release -p:TreatWarningsAsErrors=true -nologo -v minimal }
    Invoke-Step '.NET 테스트' { dotnet test Acme.sln -c Release --no-build -nologo }

    Set-Location (Join-Path $repo 'clients')
    Invoke-Step 'TS lint' { npm run lint }
    Invoke-Step 'TS typecheck · test · build' { npx turbo run typecheck test build --output-logs=errors-only }

    Write-Host ''
    Write-Host "통과: Neo.net $Version 배포본으로 만든 저장소가 빌드·테스트됩니다." -ForegroundColor Green
}
finally {
    Set-Location $root
    $ErrorActionPreference = 'Continue'
    dotnet new uninstall Neo.Templates 2>&1 | Out-Null
    if ($Keep) { Write-Host "남김: $repo" }
    else { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}
