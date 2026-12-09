<#
.SYNOPSIS
    Neo.net 프레임워크 버전을 올린다.

.EXAMPLE
    ./scripts/update-neo.ps1 -Version 1.3.0

.NOTES
    하는 일:
      1) Neo.Templates 를 그 버전으로 설치한다 (새 서비스도 같은 버전 템플릿으로 만들어진다)
      2) Directory.Packages.props 의 NeoVersion 을 바꾼다 (NuGet Neo.*)
      3) clients/ 의 package.json 에서 @neo/* 별칭 버전을 바꾼다 (npm @<owner>/*)
      4) 공통 빌드 설정(build/, src·tests Directory.Build.props, dotnet-tools.json, scripts/new-service.ps1 · add-migration.ps1)을
         새 템플릿에서 다시 가져온다 — 외부 패키지 버전(build/Neo.Packages.props)이 프레임워크와 맞아야 하기 때문이다
         (dotnet-tools.json 의 엔티티 코드 생성기 neo-codegen 도 같은 버전이 된다)
      5) 엔티티 모델(model/*/neo-codegen.json)이 있으면 새 생성기로 다시 생성한다 (생성 코드가 새 프레임워크와 맞게)
      6) npm install
    끝나면 dotnet build / dotnet test / git diff 로 확인하고 커밋한다.
    큰 버전(1.x → 2.x)은 Neo.net 저장소의 릴리스 노트에서 깨지는 변경을 먼저 확인한다.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root

$props = Get-Content Directory.Packages.props -Raw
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
$escapedOwner = [regex]::Escape($owner)
Get-ChildItem clients -Recurse -Filter package.json |
    Where-Object { $_.FullName -notmatch '[\\/]node_modules[\\/]' } |
    ForEach-Object {
        $text = [IO.File]::ReadAllText($_.FullName)
        $updated = [regex]::Replace($text, "(""npm:@$escapedOwner/[a-z0-9-]+@\^?)[^""]+("")", "`${1}$Version`${2}")
        if ($updated -ne $text) {
            [IO.File]::WriteAllText($_.FullName, $updated, [Text.UTF8Encoding]::new($false))
            Write-Host "    $($_.FullName.Substring("$root".Length + 1))"
        }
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

# 6) npm
if (Test-Path clients/package-lock.json) {
    Invoke-Native 'npm install' { Push-Location clients; try { npm install --no-audit --no-fund } finally { Pop-Location } }
}

Write-Host ''
Write-Host "완료: Neo.net $Version. dotnet build 와 dotnet test 로 확인하고 git diff 를 검토한 뒤 커밋하세요." -ForegroundColor Green
