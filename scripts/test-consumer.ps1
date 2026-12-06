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
      3) new-service.ps1 로 React+Expo 서비스와 Blazor 서비스를 만든다 (npm 은 artifacts/npm 묶음 사용)
      4) .NET 빌드(경고=오류)·테스트, TS lint·typecheck·test·build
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
    Invoke-Step '서비스: Billing (Blazor)' { & $newService -Name Billing -Web blazor -HttpPort 5311 -HttpsPort 7311 -SkipMigrations -LocalPackages $artifacts }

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
