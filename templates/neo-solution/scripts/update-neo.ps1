<#
.SYNOPSIS
    Neo.net 프레임워크 버전을 올린다.

.EXAMPLE
    ./scripts/update-neo.ps1 -Version 1.3.0
    ./scripts/update-neo.ps1 -Version 1.3.0 -UpdateClientConfig   # 서비스 TS 설정도 새 템플릿 것으로

.NOTES
    하는 일:
      1) Neo.Templates 를 그 버전으로 설치한다 (새 서비스도 같은 버전 템플릿으로 만들어진다)
      2) Directory.Packages.props 의 NeoVersion 을 바꾼다 (NuGet Neo.*)
      3) clients/ 의 package.json 에서 @neo/* 별칭 버전을 바꾼다 (npm @<owner>/*).
         로컬 배포본으로 만든 저장소(new-service.ps1 -LocalPackages)의 "file:…/<owner>-<패키지>-<버전>.tgz" 도 새 버전 파일로 바꾼다
      4) 공통 빌드 설정(build/, src·tests Directory.Build.props, dotnet-tools.json, scripts/new-service.ps1 · add-migration.ps1)을
         새 템플릿에서 다시 가져온다 — 외부 패키지 버전(build/Neo.Packages.props)이 프레임워크와 맞아야 하기 때문이다
         (dotnet-tools.json 의 엔티티 코드 생성기 neo-codegen 도 같은 버전이 된다)
      5) 엔티티 모델(model/*/neo-codegen.json)이 있으면 새 생성기로 다시 생성한다 (생성 코드가 새 프레임워크와 맞게)
      6) 서비스 TS 설정(clients/packages/<서비스>-api 의 orval · fetcher, 앱의 vite · tsconfig …)을 새 템플릿과 비교해
         다른 파일을 알려 준다 — 서비스를 만들 때 복사한 저장소 코드라 바꾸지 않는다 (새 기능 설정이 빠졌는지 확인용).
         -UpdateClientConfig 면 템플릿 것으로 바꾸고 TS 클라이언트를 다시 생성한다
      7) npm install
    끝나면 dotnet build / dotnet test / git diff 로 확인하고 커밋한다.
    큰 버전(1.x → 2.x)은 Neo.net 저장소의 릴리스 노트에서 깨지는 변경을 먼저 확인한다.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version,
    [switch]$UpdateClientConfig
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root

# Windows PowerShell 5.1 의 Get-Content 는 BOM 없는 UTF-8 을 시스템 코드 페이지로 읽는다 — 다시 쓰면 한글 주석이 깨지므로 UTF-8 로 읽는다
$props = [IO.File]::ReadAllText((Join-Path $root 'Directory.Packages.props'))
$current = [regex]::Match($props, '<NeoVersion>([^<]+)</NeoVersion>').Groups[1].Value
$owner = [regex]::Match($props, '<NeoPackageOwner>([^<]+)</NeoPackageOwner>').Groups[1].Value
if (-not $current -or -not $owner) { throw 'Directory.Packages.props 에 NeoVersion / NeoPackageOwner 가 없습니다.' }
Write-Host "Neo.net $current → $Version" -ForegroundColor Cyan

function Invoke-Native([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$title 실패 (exit $LASTEXITCODE)" }
}

function Write-Utf8([string]$path, [string]$text) {
    [IO.File]::WriteAllText((Join-Path $root $path), $text, [Text.UTF8Encoding]::new($false))
}

# 1) 템플릿
Invoke-Native "Neo.Templates $Version 설치" { dotnet new install "Neo.Templates::$Version" --force | Out-Null }

# 2) NuGet 버전
Write-Utf8 'Directory.Packages.props' ($props -replace '<NeoVersion>[^<]+</NeoVersion>', "<NeoVersion>$Version</NeoVersion>")

# 3) npm 별칭 버전:  "@neo/client": "npm:@owner/client@^1.2.0"
#    로컬 배포본:      "@neo/client": "file:D:/Neo.net/artifacts/npm/owner-client-1.2.0.tgz" → 같은 폴더의 새 버전 파일
$escapedOwner = [regex]::Escape($owner)
#    (지금 버전이 아니어도 바꾼다 — 예전 스크립트가 버전만 올리고 경로를 남긴 저장소)
$localTarball = "(""file:[^""]*?/$escapedOwner-[a-z0-9-]+?-)\d+\.\d+\.\d+[^""/]*?(\.tgz"")"
$missingTarballs = [Collections.Generic.List[string]]::new()
Get-ChildItem clients -Recurse -Filter package.json |
    Where-Object { $_.FullName -notmatch '[\\/]node_modules[\\/]' } |
    ForEach-Object {
        $text = [IO.File]::ReadAllText($_.FullName)
        $updated = [regex]::Replace($text, "(""npm:@$escapedOwner/[a-z0-9-]+@\^?)[^""]+("")", "`${1}$Version`${2}")
        $updated = [regex]::Replace($updated, $localTarball, "`${1}$Version`${2}")
        foreach ($m in [regex]::Matches($updated, '"file:([^"]+\.tgz)"')) {
            if (-not (Test-Path $m.Groups[1].Value)) { $missingTarballs.Add($m.Groups[1].Value) }
        }
        if ($updated -ne $text) {
            [IO.File]::WriteAllText($_.FullName, $updated, [Text.UTF8Encoding]::new($false))
            Write-Host "    $($_.FullName.Substring("$root".Length + 1))"
        }
    }
if ($missingTarballs.Count -gt 0) {
    Write-Host "로컬 배포본 파일이 없습니다 — Neo.net 저장소에서 ./scripts/pack-framework.ps1 -Version $Version 을 먼저 실행하세요:" -ForegroundColor Yellow
    $missingTarballs | Select-Object -Unique | ForEach-Object { Write-Host "    $_" }
}

# 4) 공통 빌드 설정을 새 템플릿에서 다시 가져온다
$temp = Join-Path ([IO.Path]::GetTempPath()) "neo-update-$([guid]::NewGuid().ToString('n'))"
try {
    Invoke-Native '공통 설정 가져오기' { dotnet new neo-solution -n NeoUpdate -o $temp --packageOwner $owner | Out-Null }
    foreach ($file in 'build/Neo.Common.props', 'build/Neo.Packages.props', 'src/Directory.Build.props',
                      'tests/Directory.Build.props', 'dotnet-tools.json', 'scripts/new-service.ps1', 'scripts/add-migration.ps1',
                      'scripts/update-neo.ps1') {
        Copy-Item (Join-Path $temp $file) (Join-Path $root $file) -Force
    }
}
finally { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }

# 5) 엔티티 모델 → 새 생성기로 다시 생성
$models = @(Get-ChildItem model -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path (Join-Path $_.FullName 'neo-codegen.json') })
if ($models) {
    Invoke-Native 'dotnet tool restore' { dotnet tool restore }
    foreach ($model in $models) {
        Invoke-Native "엔티티 모델 다시 생성: model/$($model.Name)" { dotnet neo-codegen generate "model/$($model.Name)" }
    }
}

# 6) 서비스 TS 설정 비교 — 서비스를 만들 때 템플릿에서 복사한 설정(orval · fetcher · vite · tsconfig …)은
#    저장소 코드라 위에서 바꾸지 않는다. 새 템플릿으로 같은 서비스를 임시로 만들어 다른 파일을 알려 준다.
#    -UpdateClientConfig 면 템플릿 것으로 바꾼다 (손으로 고친 부분은 git diff 로 확인해 되살린다).
$clientFiles = @(
    'clients/packages/{0}-api/orval.config.ts', 'clients/packages/{0}-api/tsconfig.json',
    'clients/packages/{0}-api/src/fetcher.ts', 'clients/packages/{0}-api/src/i18n.ts', 'clients/packages/{0}-api/src/index.ts',
    'clients/apps/{0}-web/vite.config.ts', 'clients/apps/{0}-web/tsconfig.json',
    'clients/apps/{0}-mobile/metro.config.js', 'clients/apps/{0}-mobile/tsconfig.json')
$changedPackages = [Collections.Generic.List[string]]::new()
$differences = [Collections.Generic.List[string]]::new()
$copied = [Collections.Generic.List[string]]::new()
$compareRoot = Join-Path $root "artifacts/neo-update/$Version"
$services = @(Get-ChildItem src/Services -Directory -ErrorAction SilentlyContinue |
    Where-Object { Test-Path (Join-Path $root "clients/packages/$($_.Name.ToLowerInvariant())-api") })
foreach ($service in $services) {
    $name = $service.Name
    $lower = $name.ToLowerInvariant()
    $web = if (Test-Path "clients/apps/$lower-web") { 'react' } else { 'none' }
    $mobile = if (Test-Path "clients/apps/$lower-mobile") { 'expo' } else { 'none' }
    # 포트는 vite 프록시 주소에 들어간다 — 서비스의 launchSettings 에서 읽는다
    $httpPort = '5299'; $httpsPort = '7299'
    $launch = "src/Services/$name/Neo.$name.Web/Properties/launchSettings.json"
    if (Test-Path $launch) {
        $text = [IO.File]::ReadAllText((Join-Path $root $launch))
        if ($text -match 'http://localhost:(\d+)') { $httpPort = $Matches[1] }
        if ($text -match 'https://localhost:(\d+)') { $httpsPort = $Matches[1] }
    }
    $serviceTemp = Join-Path ([IO.Path]::GetTempPath()) "neo-update-$([guid]::NewGuid().ToString('n'))"
    try {
        Invoke-Native "서비스 TS 설정 비교: $name" {
            dotnet new neo-service -n $name -o $serviceTemp --web $web --mobile $mobile --httpPort $httpPort --httpsPort $httpsPort `
                --framework package --neoVersion $Version --packageOwner $owner --sample false --addToSolution false | Out-Null
        }
        foreach ($pattern in $clientFiles) {
            $relative = $pattern -f $lower
            $fresh = Join-Path $serviceTemp $relative
            $mine = Join-Path $root $relative
            if (-not (Test-Path $fresh) -or -not (Test-Path $mine)) { continue }
            # 공백 · 줄바꿈은 무시한다 — biome 가 서비스 이름 길이에 따라 줄을 다르게 접는다
            $normalize = { param($path) (Get-Content $path -Raw -Encoding utf8) -replace '\s+', '' }
            if ((& $normalize $fresh) -eq (& $normalize $mine)) { continue }
            if ($UpdateClientConfig) {
                Copy-Item $fresh $mine -Force
                $copied.Add($relative)
                if ($relative -like 'clients/packages/*') { if (-not $changedPackages.Contains("@neo/$lower-api")) { $changedPackages.Add("@neo/$lower-api") } }
            }
            else {
                $copy = Join-Path $compareRoot $relative
                New-Item -ItemType Directory -Force (Split-Path $copy) | Out-Null
                Copy-Item $fresh $copy -Force
            }
            $differences.Add($relative)
        }
    }
    finally { Remove-Item $serviceTemp -Recurse -Force -ErrorAction SilentlyContinue }
}

# 7) npm (TS 패키지 설정을 바꿨으면 클라이언트 코드도 다시 생성)
if (Test-Path clients/package-lock.json) {
    Invoke-Native 'npm install' { Push-Location clients; try { npm install --no-audit --no-fund } finally { Pop-Location } }
    if ($copied.Count -gt 0) {
        # 템플릿 것은 이름 길이가 달라 서식이 어긋날 수 있다 — 저장소의 biome 로 맞춘다
        $files = @($copied | ForEach-Object { $_.Substring('clients/'.Length) })
        Invoke-Native 'biome 서식 맞추기' { Push-Location clients; try { npx biome check --write @files | Out-Null } finally { Pop-Location } }
    }
    foreach ($package in $changedPackages) {
        Invoke-Native "TS 클라이언트 다시 생성: $package" { Push-Location clients; try { npm run generate -w $package } finally { Pop-Location } }
    }
}

Write-Host ''
if ($differences.Count -gt 0) {
    if ($UpdateClientConfig) {
        Write-Host '서비스 TS 설정을 새 템플릿 것으로 바꿨습니다 — 손으로 고친 부분이 있었다면 git diff 로 확인해 되살리세요:' -ForegroundColor Yellow
        $differences | ForEach-Object { Write-Host "    $_" }
    }
    else {
        Write-Host '서비스 TS 설정이 새 템플릿과 다릅니다 (새 기능 설정이 빠졌을 수 있습니다). 템플릿 것은 artifacts/neo-update 에 두었습니다:' -ForegroundColor Yellow
        $differences | ForEach-Object { Write-Host "    git diff --no-index $_ artifacts/neo-update/$Version/$_" }
        Write-Host "  한 번에 바꾸려면: ./scripts/update-neo.ps1 -Version $Version -UpdateClientConfig" -ForegroundColor Yellow
    }
    Write-Host ''
}
Write-Host "완료: Neo.net $Version. dotnet build 와 dotnet test 로 확인하고 git diff 를 검토한 뒤 커밋하세요." -ForegroundColor Green
