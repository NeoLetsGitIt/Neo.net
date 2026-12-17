<#
.SYNOPSIS
    Unity 패키지(clients/unity/com.neoletsgitit.client)의 Plugins 폴더에 클라이언트 SDK DLL 을 모은다.

.DESCRIPTION
    Neo.Client.Realtime · Neo.Client.World 를 netstandard2.1 로 publish 해 SDK(Neo.Client · Neo.Client.Realtime · Neo.Client.World · Neo.World.Protocol · Neo.Identity.Contracts · Neo.Economy.Contracts)와
    의존 DLL(System.Text.Json, SignalR 클라이언트, Microsoft.Extensions.* 등)을 Plugins 에 복사한다.
    Plugins 의 DLL 은 커밋하지 않는다 (.gitignore).

.EXAMPLE
    ./scripts/pack-unity.ps1
    ./scripts/pack-unity.ps1 -SkipShared          # Neo.* DLL 만 (System.Text.Json 등은 프로젝트에 이미 있을 때)
    ./scripts/pack-unity.ps1 -Configuration Debug
    ./scripts/pack-unity.ps1 -SkipWebGL           # WebGL 실시간 브리지(JS 번들)를 만들지 않는다 — Node 가 없을 때

.NOTES
    Unity 가 기본으로 주는 어셈블리(netstandard, mscorlib, System.*)는 publish 결과에 없으므로 따로 뺄 것이 없다.
    같은 이름의 DLL 이 다른 플러그인에도 있으면 Unity 가 "Multiple precompiled assemblies with the same name" 오류를 낸다 — -SkipShared 로 피한다.
#>
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$SkipShared,
    # WebGL 실시간 브리지 Plugins/WebGL/NeoRealtimeBridge.jspre (브라우저 @microsoft/signalr 묶음)를 만들지 않는다. 만들려면 clients 에서 npm install 이 되어 있어야 한다
    [switch]$SkipWebGL
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$projects = @(
    (Join-Path $root 'src/Framework/Client/Neo.Client.Realtime/Neo.Client.Realtime.csproj'),
    # 월드(MMORPG 존 서버) SDK — WebGL 은 Runtime/World/NeoWorldSocket.jslib 전송으로 (NeoWorldUnity.Options)
    (Join-Path $root 'src/Framework/Client/Neo.Client.World/Neo.Client.World.csproj')
)
$plugins = Join-Path $root 'clients/unity/com.neoletsgitit.client/Plugins'
$publish = Join-Path $root 'artifacts/unity/publish'

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
foreach ($project in $projects) {
    dotnet publish $project -c $Configuration -f netstandard2.1 -o $publish --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 실패 ($LASTEXITCODE): $project" }
}

# 이전에 모은 DLL·PDB 를 지운다 (.gitignore · README.md · Unity 의 .meta 는 남긴다 — .meta 는 DLL 과 짝이라 같이 지운다)
Get-ChildItem $plugins -File | Where-Object { $_.Extension -in '.dll', '.pdb', '.xml' -or $_.Name -match '\.(dll|pdb|xml)\.meta$' } | Remove-Item -Force

$files = Get-ChildItem $publish -File | Where-Object { $_.Extension -in '.dll', '.pdb', '.xml' }
if ($SkipShared) { $files = $files | Where-Object { $_.Name -like 'Neo.*' } }
$files | Copy-Item -Destination $plugins

Write-Host "Unity Plugins 에 $(@($files | Where-Object Extension -eq '.dll').Count)개 DLL 을 모았습니다: $plugins"
Get-ChildItem $plugins -Filter *.dll | ForEach-Object { Write-Host "  $($_.Name)" }

# WebGL: C# SignalR 클라이언트는 WebGL 에서 동작하지 않으므로 브라우저 SignalR 을 묶은 브리지를 넣는다
# (Runtime/Realtime/NeoRealtime.jslib 가 부르고, NeoRealtime.Create 가 WebGL 빌드에서 NeoWebGLRealtimeConnection 을 고른다)
if (-not $SkipWebGL) {
    Push-Location (Join-Path $root clients)
    try {
        npm run build -w @neo/unity-webgl --silent | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "WebGL 브리지 빌드 실패 ($LASTEXITCODE) — clients 에서 npm install 을 했는지 확인하세요 (또는 -SkipWebGL)" }
    }
    finally { Pop-Location }
    $webgl = Join-Path $plugins WebGL
    New-Item -ItemType Directory -Force $webgl | Out-Null
    Copy-Item (Join-Path $root clients/packages/neo-unity-webgl/dist/NeoRealtimeBridge.jspre) $webgl -Force
    Write-Host "WebGL 실시간 브리지: $(Join-Path $webgl NeoRealtimeBridge.jspre)"
}
