<#
.SYNOPSIS
    Neo.net 프레임워크 배포본을 만든다: NuGet(Neo.*, 생성기 도구 Neo.CodeGen), npm(@<owner>/client·i18n·ui·react), 템플릿(Neo.Templates).

.EXAMPLE
    ./scripts/pack-framework.ps1 -Version 1.2.0
    ./scripts/pack-framework.ps1 -Version 1.2.0-preview.1 -Owner myorg

.NOTES
    결과: artifacts/nuget/*.nupkg, artifacts/npm/*.tgz
    올리기는 .github/workflows/publish-framework.yml 이 한다 (framework-v1.2.0 태그).
    모든 배포본은 같은 버전이다. 받는 저장소는 Directory.Packages.props 의 NeoVersion 하나로 맞춘다.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version,
    [ValidatePattern('^[a-z0-9-]+$')][string]$Owner = 'neoletsgitit'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root
$artifacts = Join-Path $root 'artifacts'
$nugetOut = Join-Path $artifacts 'nuget'
$npmOut = Join-Path $artifacts 'npm'

# 폴더 복사 (Windows·Linux 공용 — CI 는 ubuntu 의 pwsh). 빌드·패키지 산출물은 뺀다
function Copy-Tree([string]$from, [string]$to) {
    $base = (Resolve-Path $from).Path
    Get-ChildItem $base -Recurse -File -Force |
        Where-Object { $_.FullName.Substring($base.Length) -notmatch '[\\/](node_modules|bin|obj|\.turbo|\.expo|dist)[\\/]' } |
        ForEach-Object {
            $dest = Join-Path $to $_.FullName.Substring($base.Length + 1)
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            Copy-Item $_.FullName $dest
        }
}

function Invoke-Step([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$title 실패 (exit $LASTEXITCODE)" }
}

Remove-Item $nugetOut, $npmOut, (Join-Path $artifacts 'templates') -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $nugetOut, $npmOut | Out-Null

# 0) 받는 저장소의 버전 목록(neo-solution/Directory.Packages.props)에 모든 프레임워크 패키지가 있는지
$solutionProps = Get-Content templates/neo-solution/Directory.Packages.props -Raw
#    프로젝트는 기능 그룹 폴더(src/Framework/<그룹>/<프로젝트>) 아래에 있다.
#    (IsPackable=false 인 프로젝트 — 예: MAUI 워크로드가 필요한 Neo.Maui — 는 NuGet 묶음이 아니라서 뺀다)
$missing = Get-ChildItem src/Framework -Directory -Recurse -Depth 1 | Where-Object { Test-Path (Join-Path $_.FullName "$($_.Name).csproj") } |
    Where-Object { (Get-Content (Join-Path $_.FullName "$($_.Name).csproj") -Raw) -notmatch '<IsPackable>false</IsPackable>' } |
    Where-Object { $solutionProps -notmatch "Include=""$([regex]::Escape($_.Name))""" } | ForEach-Object Name
if ($missing) { throw "templates/neo-solution/Directory.Packages.props 에 PackageVersion 이 없습니다: $($missing -join ', ')" }

# 1) NuGet: 프레임워크
Invoke-Step "NuGet Neo.* $Version" {
    dotnet pack Neo.Framework.slnf -c Release -o $nugetOut -p:Version=$Version -nologo -v minimal
}

# 1-1) NuGet: 엔티티 코드 생성기 (dotnet 도구 neo-codegen) — 같은 버전으로, neo-solution 의 dotnet-tools.json 이 받는다
Invoke-Step "NuGet Neo.CodeGen (dotnet 도구) $Version" {
    dotnet pack tools/Neo.CodeGen/Neo.CodeGen.csproj -c Release -o $nugetOut -p:Version=$Version -nologo -v minimal
}

# 2) npm: 공용 TS 패키지
Invoke-Step "npm @$Owner/* $Version" {
    Push-Location clients
    try { node scripts/pack-shared.mjs --version $Version --scope $Owner --out $npmOut }
    finally { Pop-Location }
}

# 3) 템플릿: 내용을 모아서 버전·소유자를 기본값으로 기록한 뒤 pack
Invoke-Step "Neo.Templates $Version" {
    $stage = Join-Path $artifacts 'templates'
    New-Item -ItemType Directory -Force $stage | Out-Null
    Copy-Item templates/Neo.Templates.csproj $stage
    Copy-Item src/Framework/PACKAGE.md (Join-Path $stage 'README.md')

    # neo-service: 저장소 그대로
    Copy-Tree templates/neo-service (Join-Path $stage 'neo-service')

    # neo-solution: 전용 파일 + 이 저장소와 똑같이 써야 하는 공통 파일
    Copy-Tree templates/neo-solution (Join-Path $stage 'neo-solution')
    $shared = [ordered]@{
        'build/Neo.Common.props'      = 'build/Neo.Common.props'
        'Directory.Packages.props'    = 'build/Neo.Packages.props'
        'src/Directory.Build.props'   = 'src/Directory.Build.props'
        'tests/Directory.Build.props' = 'tests/Directory.Build.props'
        'dotnet-tools.json'           = 'dotnet-tools.json'
        'scripts/new-service.ps1'     = 'scripts/new-service.ps1'
        'scripts/add-migration.ps1'   = 'scripts/add-migration.ps1'
        'clients/turbo.json'          = 'clients/turbo.json'
        'clients/tsconfig.base.json'  = 'clients/tsconfig.base.json'
        'clients/biome.json'          = 'clients/biome.json'
        '.github/workflows/expo-release.yml' = '.github/workflows/expo-release.yml'
    }
    foreach ($entry in $shared.GetEnumerator()) {
        $target = Join-Path $stage "neo-solution/$($entry.Value)"
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $entry.Key $target -Force
    }

    # neo-solution 의 dotnet 도구 목록에 생성기를 더한다 (이 저장소는 소스를 dotnet run 으로 돌린다).
    # 버전 자리 0.0.0-neo 는 dotnet new 가 neoVersion 으로 바꾼다 → NuGet Neo.* 와 같은 버전. update-neo.ps1 이 이 파일을 다시 가져오므로 함께 오른다
    $toolsJson = Join-Path $stage 'neo-solution/dotnet-tools.json'
    $text = [IO.File]::ReadAllText($toolsJson)
    if ($text -match '"neo\.codegen"') { throw 'dotnet-tools.json 에 neo.codegen 이 이미 있습니다.' }
    $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $entry = (@('"tools": {', '    "neo.codegen": {', '      "version": "0.0.0-neo",', '      "commands": [', '        "neo-codegen"', '      ],', '      "rollForward": false', '    },') -join $nl)
    $updated = ([regex]'"tools":\s*\{\s*').Replace($text, $entry + $nl + '    ', 1)
    if ($updated -eq $text) { throw 'dotnet-tools.json 에서 "tools" 를 찾지 못했습니다.' }
    [IO.File]::WriteAllText($toolsJson, $updated, [Text.UTF8Encoding]::new($false))

    # 템플릿 기본값 = 이번 배포 버전과 소유자 (dotnet new neo-solution 만 해도 맞는 버전을 받는다)
    foreach ($name in 'neo-solution', 'neo-service') {
        $file = Join-Path $stage "$name/.template.config/template.json"
        $text = [IO.File]::ReadAllText($file)
        $text = $text.Replace('"defaultValue": "0.0.0-neo"', """defaultValue"": ""$Version""")
        $text = $text.Replace('"defaultValue": "neoletsgitit"', """defaultValue"": ""$Owner""")
        if ($text -notmatch [regex]::Escape("""defaultValue"": ""$Version""")) { throw "$name 템플릿에 버전을 기록하지 못했습니다." }
        [IO.File]::WriteAllText($file, $text, [Text.UTF8Encoding]::new($false))
    }

    dotnet pack (Join-Path $stage 'Neo.Templates.csproj') -c Release -o $nugetOut -p:Version=$Version -nologo -v minimal
}

Write-Host ''
Write-Host "완료: Neo.net $Version" -ForegroundColor Green
Get-ChildItem $nugetOut, $npmOut | ForEach-Object { Write-Host "  $($_.FullName.Substring($root.Length + 1))" }
