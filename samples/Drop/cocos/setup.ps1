# Neo Drop Cocos 프로젝트 준비: 저장소의 TS SDK 를 npm 패키지로 묶어(artifacts/npm) 이 프로젝트에 설치한다.
# 배포본(GitHub Packages)을 쓰려면 package.json 의 "@neo/game-client" 를 "npm:@neoletsgitit/game-client@^1.2.0" 으로 바꾼다 (clients/cocos/README.md §1).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '../../..')
Push-Location (Join-Path $root 'clients')
try { node scripts/pack-shared.mjs --version 0.0.0-local --out ../artifacts/npm } finally { Pop-Location }
Push-Location $PSScriptRoot
try { npm install } finally { Pop-Location }
