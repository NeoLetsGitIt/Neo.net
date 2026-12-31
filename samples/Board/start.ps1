# 보드게임 샘플: 웹을 빌드하고 서버를 켠다. -Lan 이면 같은 네트워크의 다른 기기에서도 들어올 수 있다.
param([int]$Port = 5230, [switch]$Lan)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$server = Join-Path $PSScriptRoot 'Neo.Board.Server'

Push-Location (Join-Path $root 'clients')
try {
    if (-not (Test-Path 'node_modules')) { npm ci; if ($LASTEXITCODE) { throw 'npm ci 실패' } }
    $env:NEO_SPA_OUT = Join-Path $server 'wwwroot\app'
    npm run build -w '@neo/board-web'
    if ($LASTEXITCODE) { throw '웹 빌드 실패' }
}
finally { Remove-Item Env:NEO_SPA_OUT -ErrorAction SilentlyContinue; Pop-Location }

# 방금 원본으로 다시 빌드한다 — 켜 둔 동안 적용했던 설정 사본은 버린다
$settings = Join-Path $server 'settings'
if (Test-Path $settings) { Remove-Item -Recurse -Force $settings }

$address = if ($Lan) { '0.0.0.0' } else { 'localhost' }
Write-Host "http://localhost:$Port/app/  (여러 명으로 시험: ?profile=a, ?profile=b)"
Push-Location $server
try { dotnet run --no-launch-profile --urls "http://${address}:$Port" }
finally { Pop-Location }
