# 모락모락 부엌: 웹을 빌드하고 브라우저로 연다. -Lan 이면 같은 네트워크의 폰에서도 들어올 수 있다.
param([int]$Port = 5240, [switch]$Lan)
$ErrorActionPreference = 'Stop'
if (-not (Get-Command npm.cmd -ErrorAction SilentlyContinue)) { throw "Node.js(npm)를 찾지 못했습니다. 'winget install OpenJS.NodeJS.LTS' 로 설치하세요." }

Push-Location (Join-Path $PSScriptRoot '..\..\clients')
try {
    if (-not (Test-Path 'node_modules')) { npm ci; if ($LASTEXITCODE) { throw 'npm ci 실패' } }
    npm run build -w '@neo/cook-web'
    if ($LASTEXITCODE) { throw '웹 빌드 실패' }
    $address = if ($Lan) { '0.0.0.0' } else { 'localhost' }
    npm run preview -w '@neo/cook-web' -- --port $Port --host $address --open
}
finally { Pop-Location }
