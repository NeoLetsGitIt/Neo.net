<#
.SYNOPSIS
    Neo.net 표준 서비스를 만든다 (dotnet new neo-service + 솔루션 등록 + 마이그레이션 + TS 클라이언트 생성).

.EXAMPLE
    ./scripts/new-service.ps1 -Name Orders                        # React 웹 (기본)
    ./scripts/new-service.ps1 -Name Orders -Web blazor            # C# 화면
    ./scripts/new-service.ps1 -Name Orders -Web react -Mobile expo -HttpPort 5230
    ./scripts/new-service.ps1 -Name Orders -Web none              # API 만
    ./scripts/new-service.ps1 -Name Orders -LocalPackages D:/Neo.net/artifacts   # 아직 올리지 않은 배포본으로 시험 (패키지 모드)
    ./scripts/new-service.ps1 -Name Orders -Model                 # + 엔티티 모델(model/Orders) → 생성 코드 · SQL
    ./scripts/new-service.ps1 -Name Orders -Model -Data ef        # + 엔티티 모델 → 생성 코드 (EF Core 저장소, 테이블은 EF 마이그레이션)
    ./scripts/new-service.ps1 -Name Orders -Model -Data ef -NoSample   # 예시 없이: 회원 기능 · 빈 첫 화면 · 빈 모델로 시작
    ./scripts/new-service.ps1 -Name Orders -Model -Data ef -Client     # + C# API 클라이언트 Neo.Orders.Client (Unity · Godot · .NET 앱, 생성 <엔티티>ApiClient)
    ./scripts/new-service.ps1 -Name Orders -Model -Data ef -TsClient   # + TS API 클라이언트 clients/packages/orders-game (Cocos · 웹 게임, 생성 <엔티티>Api)

.NOTES
    저장소 루트에서 실행한다. Neo.net 저장소와 dotnet new neo-solution 으로 만든 저장소 양쪽에서 쓴다.
      Neo.net 저장소   → 프레임워크를 src/Framework 소스로 참조 (framework=source)
      그 밖의 저장소   → NuGet·npm 패키지로 참조 (framework=package, 버전은 Directory.Packages.props 의 NeoVersion)
    만들어지는 것:
      src/Services/<Name>/Neo.<Name>.{Domain(예시가 있을 때만),Contracts,Application,Infrastructure,Migrations.*,Web}
      tests/Services/Neo.<Name>.Tests
      clients/apps/<name>-web | <name>-mobile, clients/packages/<name>-api, clients/openapi/<name>.json  (React/Expo 선택 시)
      src/Services/<Name>/Neo.<Name>.Client  (-Client 선택 시 — Contracts 는 netstandard2.1;net10.0)
      clients/packages/<name>-game  (-TsClient 선택 시 — @neo/game-client 기반 생성 TS 클라이언트)
      model/<Name> (neo-codegen.json · 예시 엔티티 Note — -NoSample 이면 빈 모델), 각 프로젝트의 Generated/, database/<Name>/<엔진>  (-Model 선택 시, database 는 -Data procedures 만)
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Z][A-Za-z0-9]+$')][string]$Name,
    [ValidateSet('react', 'blazor', 'none')][string]$Web = 'react',
    [ValidateSet('expo', 'none')][string]$Mobile = 'none',
    [int]$HttpPort = 5200,
    [int]$HttpsPort = 7200,
    [switch]$SkipMigrations,
    # 패키지 모드에서 GitHub Packages 대신 pack-framework.ps1 결과(artifacts/)의 npm 묶음을 쓴다. 배포 전 시험용
    [string]$LocalPackages,
    # 엔티티 모델 폴더(model/<Name>)와 생성 코드 연결 (docs/ENTITY_CODEGEN.md §11.4).
    # 생성기: Neo.net 저장소는 tools/Neo.CodeGen 소스, 그 밖은 dotnet-tools.json 의 도구 neo-codegen (프레임워크와 같은 버전)
    [switch]$Model,
    # -Model 의 오류 SQLSTATE 접두어 (기본: 이름의 앞 두 글자를 대문자로, Orders → OR)
    [ValidatePattern('^[A-Z][A-Z0-9]$')][string]$ErrorPrefix,
    # -Model 의 데이터 접근 (§11.5): procedures = 생성 저장 프로시저 + DB 스크립트(database/<Name>), ef = EF Core 저장소 (테이블은 EF 마이그레이션)
    [ValidateSet('procedures', 'ef')][string]$Data = 'procedures',
    # 예시(손코드 Item 화면 · API · 테스트, -Model 이면 생성 예시 Note)를 빼고 회원 기능 · 빈 첫 화면만 만든다 — 실제 서비스를 바로 시작할 때
    [switch]$NoSample,
    # C# API 클라이언트 프로젝트 Neo.<Name>.Client (Neo.Client 기반 — Unity · Godot · .NET 앱). -Model 이면 생성기가 엔티티 API 마다 <엔티티>ApiClient 를 만든다 (§11.6)
    [switch]$Client,
    # TS 게임 · 앱 API 클라이언트 패키지 clients/packages/<name>-game (@neo/game-client 기반 — Cocos Creator · 웹 게임). -Model 이 필요하다 (§11.7)
    [switch]$TsClient
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root
$lower = $Name.ToLowerInvariant()

if (Test-Path "src/Services/$Name") { throw "src/Services/$Name 이 이미 있습니다." }
if ($Model -and (Test-Path "model/$Name")) { throw "model/$Name 이 이미 있습니다." }
$codegenProject = 'tools/Neo.CodeGen/Neo.CodeGen.csproj'
$codegenSource = Test-Path $codegenProject
$codegenCommand = if ($codegenSource) { "dotnet run --project $codegenProject --" } else { 'dotnet neo-codegen' }
if ($Model -and -not $codegenSource -and -not ((Test-Path dotnet-tools.json) -and ((Get-Content dotnet-tools.json -Raw) -match '"neo\.codegen"'))) {
    throw "-Model 에는 생성기 neo-codegen 이 필요한데 dotnet-tools.json 에 neo.codegen 이 없습니다. ./scripts/update-neo.ps1 로 Neo.net 을 올리면 들어옵니다."
}
if (-not $ErrorPrefix) { $ErrorPrefix = $Name.Substring(0, 2).ToUpperInvariant() }
if ($PSBoundParameters.ContainsKey('Data') -and -not $Model) { throw "-Data 는 -Model 과 함께 씁니다." }

function Invoke-Step([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    # 외부 명령(npm, dotnet)은 경고를 stderr 로 쓰므로 종료 코드로만 실패를 판단한다.
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$title 실패 (exit $LASTEXITCODE)" }
}

$frameworkSource = Test-Path 'src/Framework/Core/Neo.Core/Neo.Core.csproj'
# 솔루션 등록은 아래에서 이 스크립트가 한다 — 템플릿의 등록 단계(post action)는 끈다 (.NET 10 에서 실패 메시지를 낸다)
$templateArgs = @('-n', $Name, '--web', $Web, '--mobile', $Mobile, '--httpPort', $HttpPort, '--httpsPort', $HttpsPort, '--addToSolution', 'false')

if ($frameworkSource) {
    # Neo.net 저장소: 작업 중인 템플릿 폴더를 그대로 설치한다
    Invoke-Step '템플릿 설치' { dotnet new install ./templates/neo-service --force | Out-Null }
    $templateArgs += @('--framework', 'source')
}
else {
    # 패키지로 쓰는 저장소: Directory.Packages.props 의 버전과 같은 Neo.Templates 를 설치한다
    $props = Get-Content Directory.Packages.props -Raw
    $neoVersion = [regex]::Match($props, '<NeoVersion>([^<]+)</NeoVersion>').Groups[1].Value
    $owner = [regex]::Match($props, '<NeoPackageOwner>([^<]+)</NeoPackageOwner>').Groups[1].Value
    if (-not $neoVersion -or -not $owner) { throw 'Directory.Packages.props 에 NeoVersion / NeoPackageOwner 가 없습니다.' }
    Invoke-Step "템플릿 설치 (Neo.Templates $neoVersion)" { dotnet new install "Neo.Templates::$neoVersion" --force | Out-Null }
    $templateArgs += @('--framework', 'package', '--neoVersion', $neoVersion, '--packageOwner', $owner)
}

if ($NoSample) { $templateArgs += @('--sample', 'false') }
if ($Client) { $templateArgs += @('--client', 'true') }
if ($TsClient) {
    if (-not $Model) { throw '-TsClient 는 -Model 과 함께 쓴다 (생성기가 엔티티 API 로 TS 클라이언트를 만든다).' }
    $templateArgs += @('--tsClient', 'true')
}
if ($Model) { $templateArgs += @('--model', 'true', '--errorPrefix', $ErrorPrefix, '--modelData', $Data) }

Invoke-Step "서비스 생성: $Name (web=$Web, mobile=$Mobile$(if ($Model) { ", model=$Data" })$(if ($NoSample) { ', 예시 없음' })$(if ($Client) { ', C# 클라이언트' })$(if ($TsClient) { ', TS 클라이언트' }))" {
    dotnet new neo-service @templateArgs -o .
}

# 모델 → 생성 코드 (Contracts · Application · Infrastructure · Web 의 Generated/) + database/<Name> 의 엔진별 SQL. 연결 코드가 생성 타입을 쓰므로 빌드 전에
if ($Model) {
    if ($codegenSource) {
        Invoke-Step "엔티티 모델 생성: model/$Name" { dotnet run --project $codegenProject -- generate "model/$Name" }
    }
    else {
        Invoke-Step 'dotnet tool restore (neo-codegen)' { dotnet tool restore }
        Invoke-Step "엔티티 모델 생성: model/$Name" { dotnet neo-codegen generate "model/$Name" }
    }
}

# 솔루션 등록: 템플릿의 등록 단계(post action)는 .NET 10 의 'dotnet sln add' 기본값(--include-references true) 때문에
# 이미 솔루션에 있는 프로젝트를 다시 넣으려다 실패하므로 끄고(--addToSolution false),
# 여기서 빠진 프로젝트만 참조 따라가기 없이 등록한다.
$sln = Get-ChildItem -Filter *.sln | Select-Object -First 1
if ($sln) { Invoke-Step "$($sln.Name) 에 등록" {
    $listed = dotnet sln $sln.Name list | ForEach-Object { $_.Trim().Replace('/', '\') }
    $missing = Get-ChildItem "src/Services/$Name", "tests/Services/Neo.$Name.Tests" -Recurse -Filter *.csproj |
        Where-Object { $listed -notcontains $_.FullName.Substring("$root".TrimEnd('\').Length + 1) } | ForEach-Object FullName
    if ($missing) { dotnet sln $sln.Name add --include-references false @missing | Out-Null }
} }

# 서버 전용 솔루션 필터(CI 가 빌드)에도 등록한다 — MAUI 워크로드 없이 빌드되는 목록. 필터가 없는 저장소는 .sln 만 쓴다.
if (Test-Path Neo.net.Server.slnf) { Invoke-Step 'Neo.net.Server.slnf 에 등록' {
    $slnf = Get-Content Neo.net.Server.slnf -Raw | ConvertFrom-Json
    $projects = [System.Collections.Generic.List[string]]::new()
    $slnf.solution.projects | ForEach-Object { $projects.Add($_) }
    Get-ChildItem "src/Services/$Name", "tests/Services/Neo.$Name.Tests" -Recurse -Filter *.csproj | ForEach-Object {
        $relative = $_.FullName.Substring("$root".TrimEnd('\').Length + 1)   # PowerShell 5.1 에는 GetRelativePath 가 없다
        if (-not $projects.Contains($relative)) { $projects.Add($relative) }
    }
    # ConvertTo-Json(5.1) 은 들여쓰기가 들쭉날쭉하므로 원래 모양(4칸, CRLF)으로 직접 쓴다
    $items = ($projects | Sort-Object | ForEach-Object { '            "' + $_.Replace('\', '\\') + '"' }) -join ",`r`n"
    $json = "{`r`n    `"solution`": {`r`n        `"path`": `"$($slnf.solution.path)`",`r`n        `"projects`": [`r`n$items`r`n        ]`r`n    }`r`n}`r`n"
    [IO.File]::WriteAllText((Join-Path $root 'Neo.net.Server.slnf'), $json, [Text.UTF8Encoding]::new($false))
} }

Invoke-Step '빌드' { dotnet build "src/Services/$Name/Neo.$Name.Web" -v quiet -nologo }

if (-not $SkipMigrations) {
    Invoke-Step '초기 마이그레이션 (SqlServer, MariaDb, PostgreSql, MySql)' {
        dotnet tool restore | Out-Null
        foreach ($provider in 'SqlServer', 'MariaDb', 'PostgreSql', 'MySql') {
            dotnet ef migrations add InitialCreate --project "src/Services/$Name/Neo.$Name.Migrations.$provider" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "마이그레이션($provider) 실패" }
        }
    }
}

$useTsApi = $Web -eq 'react' -or $Mobile -eq 'expo'
if ($useTsApi -or $TsClient) {
    if ($useTsApi) { Invoke-Step 'API 계약(OpenAPI) 만들기' {
        $env:NEO_UPDATE_OPENAPI = '1'
        try { dotnet test "tests/Services/Neo.$Name.Tests" --filter Openapi_contract -nologo -v quiet }
        finally { Remove-Item Env:NEO_UPDATE_OPENAPI }
    } }
    Invoke-Step 'npm install + TS 클라이언트 생성' {
        Push-Location clients
        try {
            if ($LocalPackages -and -not $frameworkSource) {
                # "npm:@owner/client@^1.2.0" → "file:<artifacts>/npm/owner-client-1.2.0.tgz"
                $npmDir = (Resolve-Path (Join-Path $LocalPackages 'npm')).Path.Replace('\', '/')
                Get-ChildItem "packages/$lower-api", "packages/$lower-game", "apps/$lower-web", "apps/$lower-mobile" -Filter package.json -ErrorAction SilentlyContinue |
                    ForEach-Object {
                        $text = [IO.File]::ReadAllText($_.FullName)
                        $text = [regex]::Replace($text, '"npm:@([a-z0-9-]+)/([a-z0-9-]+)@\^?([^"]+)"', { param($m) """file:$npmDir/$($m.Groups[1].Value)-$($m.Groups[2].Value)-$($m.Groups[3].Value).tgz""" })
                        [IO.File]::WriteAllText($_.FullName, $text, [Text.UTF8Encoding]::new($false))
                    }
            }
            npm install --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw 'npm install 실패' }
            if ($useTsApi) {
                npm run generate -w "@neo/$lower-api"
                if ($LASTEXITCODE -ne 0) { throw 'TS 클라이언트 생성 실패' }
            }
            # 서비스 이름 길이에 따라 줄바꿈·import 순서가 달라지므로 생성된 TS 코드를 저장소 규칙(Biome)으로 정리한다.
            # 배열로 묶는다 — 하나만 남으면 Where-Object 가 문자열을 돌려주고, 문자열 스플랫은 biome 이 디스크 전체를 훑게 만든다
            $generated = @(@("packages/$lower-api", "packages/$lower-game", "apps/$lower-web", "apps/$lower-mobile") | Where-Object { Test-Path $_ })
            # 대상이 없으면 biome 이 저장소 전체를 고치므로 건너뛴다
            if ($generated.Count -gt 0) { npx biome check --write @generated | Out-Null }
        }
        finally { Pop-Location }
    }
}

Write-Host ''
Write-Host "완료: src/Services/$Name" -ForegroundColor Green
Write-Host "  서버:  dotnet run --project src/Services/$Name/Neo.$Name.Web   (http://localhost:$HttpPort)"
if ($Web -eq 'react') { Write-Host "  웹:    cd clients; npm run dev -w @neo/$lower-web   (http://localhost:5173/app/)" }
if ($Mobile -eq 'expo') { Write-Host "  앱:    cd clients; npm run dev -w @neo/$lower-mobile" }
Write-Host "  테스트: dotnet test tests/Services/Neo.$Name.Tests"
if ($TsClient) { Write-Host "  TS 클라이언트: clients/packages/$lower-game (@neo/$lower-game — create$($Name)Api(neo), docs/ENTITY_CODEGEN.md §11.7)" }
if ($Client) { Write-Host "  C# 클라이언트: src/Services/$Name/Neo.$Name.Client — Unity 는 scripts/pack-unity.ps1 처럼 netstandard2.1 DLL 을 Plugins 에 넣는다" }
if ($Model) {
    Write-Host "  모델:  model/$Name/$Name.entity.xml 을 고친 뒤 $codegenCommand generate model/$Name"
    if ($Data -eq 'ef') { Write-Host "         EF 저장소 — 엔티티를 바꾼 뒤 ./scripts/add-migration.ps1 -Service $Name -Name <이름> (생성 + 4개 엔진, docs/ENTITY_CODEGEN.md §11.5)" }
    else { Write-Host "         생성 SQL(database/$Name)은 EF 마이그레이션과 따로 배포한다 (docs/ENTITY_CODEGEN.md §11.4)" }
}
