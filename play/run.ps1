# 샘플 게임의 서버와 클라이언트를 한 번에 띄운다. 같은 폴더의 .cmd 파일(더블클릭)이 부른다 — 설명은 README.md.
#   서버 빌드 → 서버 창(최소화) → 클라이언트 빌드 · 첫 import → 클라이언트 창 → 클라이언트가 모두 닫히면 서버도 정상 종료
param(
    [Parameter(Mandatory)][ValidateSet('wander3d', 'wander2d', 'chess', 'clicker', 'drop', 'board', 'boardlive')][string]$Game,
    [ValidateRange(1, 4)][int]$Players = 1,
    # 이 PC 의 서버 대신 인터넷 서버에 붙는다 ($games 의 Online)
    [switch]$Online
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$games = @{
    wander3d = @{ Title = 'Neo Wander 3D'; Server = 'samples\World\Neo.Wander.Server'; Client = 'samples\World\godot3d'; Port = 5090; ZonePort = 7777; Width = 1440; PairSize = '960x540'; Online = 'https://games.neo.pe.kr/wander'; OnlineArgs = '--websocket ' }
    wander2d = @{ Title = 'Neo Wander 2D'; Server = 'samples\World\Neo.Wander.Server'; Client = 'samples\World\godot'; Port = 5090; ZonePort = 7777; Width = 960; Online = 'https://games.neo.pe.kr/wander'; OnlineArgs = '--websocket ' }
    chess    = @{ Title = 'Neo Chess'; Server = 'samples\Chess\Neo.Chess.Server'; Client = 'samples\Chess\godot'; Port = 5070; Width = 900; Online = 'https://games.neo.pe.kr/chess' }
    clicker  = @{ Title = 'Neo Clicker'; Server = 'samples\Clicker\Neo.Clicker.Server'; Client = 'samples\Clicker\godot'; Port = 5080; Width = 720; Online = 'https://games.neo.pe.kr/clicker' }
    # Drop 의 원래 포트 5090 은 Wander 와 겹친다
    drop     = @{ Title = 'Neo Drop'; Server = 'samples\Drop\Neo.Drop.Server'; Client = $null; Port = 5095 }
    # Web: 띄우기 전에 빌드할 웹 클라이언트 (clients 의 npm 워크스페이스)
    board    = @{ Title = 'Neo Board'; Server = 'samples\Board\Neo.Board.Server'; Client = $null; Web = '@neo/board-web'; Port = 5230 }
    # 같은 서버에 붙는 전용 앱 (게임 두 가지)
    boardlive = @{ Title = 'Neo Board Live'; Server = 'samples\Board\Neo.Board.Server'; Client = 'samples\Board\godot'; Port = 5230; Width = 450; Online = 'https://games.neo.pe.kr' }
}
$g = $games[$Game]
$serverDir = Join-Path $root $g.Server
$serverName = Split-Path $serverDir -Leaf

function Write-Step([string]$text) { Write-Host "▶ $text" -ForegroundColor Cyan }

function Find-Godot {
    if ($env:GODOT -and (Test-Path $env:GODOT)) { return $env:GODOT }
    $found = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\GodotEngine.GodotEngine.Mono*\*\Godot*mono*.exe" -ErrorAction SilentlyContinue |
        Where-Object Name -NotLike '*_console.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($found) { return $found.FullName }
    $command = Get-Command godot -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    throw "Godot 4.7 .NET 판을 찾지 못했습니다. 'winget install GodotEngine.GodotEngine.Mono' 로 설치하거나 환경 변수 GODOT 에 실행 파일 경로를 넣으세요."
}

function Build-Project([string]$path, [string]$hint) {
    & dotnet build $path -c Debug --nologo -v quiet '-clp:ErrorsOnly;NoSummary'
    if ($LASTEXITCODE -ne 0) { throw "빌드 실패: $path`n$hint" }
}

# 웹 클라이언트를 서버의 wwwroot\app 으로 빌드한다
function Build-Web([string]$package) {
    Push-Location (Join-Path $root 'clients')
    try {
        if (-not (Test-Path "node_modules\$package")) {
            Write-Step '웹 패키지 설치 (처음 한 번)'
            & npm.cmd ci --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw '웹 패키지 설치 실패 (clients 폴더의 npm ci)' }
        }
        $env:NEO_SPA_OUT = Join-Path $serverDir 'wwwroot\app'
        & npm.cmd run build -w $package --silent -- --logLevel warn
        if ($LASTEXITCODE -ne 0) { throw "웹 빌드 실패: $package" }
    }
    finally { Remove-Item Env:NEO_SPA_OUT -ErrorAction SilentlyContinue; Pop-Location }
}

# 앞 창이 준비 중에 강제로 닫혔으면(Abandoned) 차례는 이미 넘어와 있다
function Enter-Gate([int]$ms) {
    try { $gate.WaitOne($ms) } catch [Threading.AbandonedMutexException] { $true }
}

function Get-ListenPorts([int]$processId) {
    @(Get-NetTCPConnection -State Listen -OwningProcess $processId -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LocalPort -Unique)
}

# 비어 있는 포트 — 쓰는 중이면 100 씩 올린다 (다른 폴더의 옛 서버가 떠 있어도 새 서버를 따로 띄운다)
function Get-FreePort([int]$port) {
    $used = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LocalPort -Unique)
    while ($used -contains $port) { $port += 100 }
    $port
}

# 이 저장소에서 빌드한 서버가 이미 떠 있으면 그 프로세스
function Find-Server {
    $found = Get-CimInstance Win32_Process -Filter "Name = '$serverName.exe' OR Name = 'dotnet.exe'" |
        Where-Object { "$($_.ExecutablePath) $($_.CommandLine)" -like "*$serverDir\bin\*\$serverName.*" } | Select-Object -First 1
    if ($found) { Get-Process -Id $found.ProcessId -ErrorAction SilentlyContinue }
}

function Get-Clients([string]$match) {
    @(Get-CimInstance Win32_Process -Filter "Name LIKE 'Godot%'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($match) })
}

# 서버 창에 Ctrl+C 를 보내 정상 종료 — 바로 죽이면 아직 저장하지 않은 캐릭터 · 골드를 잃는다.
# 다른 콘솔에 붙어야 하므로 따로 띄운 powershell 에서 한다.
function Stop-Server($process) {
    $code = @"
Add-Type -Namespace Neo -Name Con -MemberDefinition '[DllImport("kernel32")] public static extern bool FreeConsole(); [DllImport("kernel32")] public static extern bool AttachConsole(uint id); [DllImport("kernel32")] public static extern bool SetConsoleCtrlHandler(System.IntPtr h, bool add); [DllImport("kernel32")] public static extern bool GenerateConsoleCtrlEvent(uint e, uint g);'
[void][Neo.Con]::FreeConsole()
if ([Neo.Con]::AttachConsole($($process.Id))) { [void][Neo.Con]::SetConsoleCtrlHandler([IntPtr]::Zero, `$true); [void][Neo.Con]::GenerateConsoleCtrlEvent(0, 0); Start-Sleep -Milliseconds 500 }
"@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
    Start-Process powershell -ArgumentList "-NoProfile -EncodedCommand $encoded" -WindowStyle Hidden -Wait
    if ($process.WaitForExit(30000)) { Write-Host '서버를 껐습니다.' }
    else { Write-Host '서버가 아직 꺼지지 않았습니다. 서버 창을 직접 닫아 주세요.' -ForegroundColor Yellow }
}

function Start-Game {
    $Host.UI.RawUI.WindowTitle = "$($g.Title) 실행"
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET SDK(dotnet)를 찾지 못했습니다.' }
    if ($Online -and -not ($g.Online -and $g.Client)) { throw "$($g.Title) 는 브라우저로 엽니다: https://games.neo.pe.kr" }
    if ($g.Client) { $godot = Find-Godot }
    elseif ($g.Web) {
        if (-not (Get-Command npm.cmd -ErrorAction SilentlyContinue)) { throw "Node.js(npm)를 찾지 못했습니다. 'winget install OpenJS.NodeJS.LTS' 로 설치하세요." }
    }
    elseif (-not (Test-Path (Join-Path $root 'samples\Drop\cocos\build\web-desktop\index.html'))) {
        throw 'Drop 웹 빌드(samples\Drop\cocos\build\web-desktop)가 없습니다. samples\Drop\README.md 의 "실행" 2 · 3 단계로 먼저 만들어 주세요.'
    }

    # 여러 개를 잇달아 더블클릭해도 빌드가 서로 부딪히지 않게 한 번에 하나씩 준비한다
    if (-not (Enter-Gate 0)) {
        Write-Step '먼저 실행한 게임이 준비되기를 기다립니다'
        [void](Enter-Gate -1)
    }

    # 1) 서버
    $started = $false
    $server = if (-not $Online) { Find-Server }
    if ($Online) { Write-Step "인터넷 서버를 씁니다 ($($g.Online))" }
    elseif ($server) {
        $commandLine = (Get-CimInstance Win32_Process -Filter "ProcessId = $($server.Id)").CommandLine
        $ports = Get-ListenPorts $server.Id
        if ($commandLine -match '--urls[= ]\S*?:(\d+)') { $port = [int]$Matches[1] }
        elseif ($ports -contains $g.Port) { $port = $g.Port }
        else { $port = $ports | Sort-Object | Select-Object -First 1 }
        if (-not $port) { throw "$serverName 가 떠 있지만 포트가 열려 있지 않습니다. 그 서버를 닫고 다시 실행하세요." }
        Write-Step "이미 떠 있는 서버를 씁니다 (http://localhost:$port). 서버 코드를 고쳤다면 서버 창을 닫고 다시 실행하세요."
    }
    else {
        Write-Step '서버 빌드 (처음에는 몇 분 걸릴 수 있습니다)'
        Build-Project $serverDir "$serverName 가 다른 창(관리자 권한 포함)에서 떠 있으면 닫고 다시 실행하세요."
        if ($g.Web) {
            Write-Step '웹 빌드'
            Build-Web $g.Web
        }
        # 원본으로 다시 빌드했으므로 켜 둔 동안 적용했던 설정 사본은 버린다
        if (Test-Path "$serverDir\settings") { Remove-Item -Recurse -Force "$serverDir\settings" }
        $dll = Get-ChildItem "$serverDir\bin\Debug\net*\$serverName.dll" | Sort-Object LastWriteTime -Descending | Select-Object -First 1

        $port = Get-FreePort $g.Port
        if ($port -ne $g.Port) { Write-Host "  포트 $($g.Port) 을 다른 프로그램이 쓰고 있어 $port 로 띄웁니다." -ForegroundColor Yellow }
        $serverArgs = "`"$($dll.FullName)`" --urls http://localhost:$port"
        if ($g.ZonePort) { $serverArgs += " --Neo:World:TcpPort=$(Get-FreePort $g.ZonePort) --Neo:World:Entry:PublicWebSocketUrl=ws://localhost:$port/world" }

        Write-Step "서버 시작 (http://localhost:$port)"
        # 작업 폴더 = 프로젝트 폴더: dotnet run 과 같은 설정 · DB 파일을 쓴다.
        # exe 를 새 창으로 바로 띄우면 곧 종료 코드 0 으로 꺼지는 PC 가 있어 (서명 없는 새 exe) dotnet 으로 dll 을 띄운다
        $server = Start-Process dotnet -ArgumentList $serverArgs -WorkingDirectory $serverDir -WindowStyle Minimized -PassThru
        $started = $true
        $deadline = (Get-Date).AddSeconds(60)
        while ((Get-ListenPorts $server.Id) -notcontains $port) {
            if ($server.HasExited) { throw "서버가 바로 꺼졌습니다. 원인 보기: dotnet run --project $($g.Server) --urls http://localhost:$port" }
            if ((Get-Date) -gt $deadline) { throw '서버가 60초 안에 준비되지 않았습니다. 서버 창을 확인하세요.' }
            Start-Sleep -Milliseconds 300
        }
    }

    try {
        $url = if ($Online) { $g.Online } else { "http://localhost:$port" }
        # 이 PC 의 서버와 계정이 섞이지 않게 이름을 따로 쓴다
        $account = if ($Online) { 'online' } else { 'player' }
        if (-not $g.Client) {
            Write-Step "브라우저로 엽니다: $url"
            if ($Players -eq 1) { Start-Process $url }
            else { foreach ($i in 1..$Players) { Start-Process "$url/app/?profile=player$i"; Start-Sleep -Milliseconds 500 } } # 탭마다 다른 계정
            $gate.ReleaseMutex()
            if ($started) { [void](Read-Host "`n다 했으면 이 창에서 Enter 를 누르세요. 서버를 끕니다") }
            return
        }

        # 2) 클라이언트
        $clientDir = Join-Path $root $g.Client
        $pathArg = "--path `"$clientDir`""
        $running = @(Get-Clients $pathArg)
        if ($running.Count -eq 0) {
            Write-Step '클라이언트 빌드'
            Build-Project $clientDir ''
            $stamp = Join-Path $clientDir '.godot\play-import.stamp'
            $newest = Get-ChildItem $clientDir -Recurse -File | Where-Object { $_.FullName -notmatch '\\(\.godot|bin|obj)\\' } |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if (-not (Test-Path $stamp) -or (Get-Item $stamp).LastWriteTime -lt $newest.LastWriteTime) {
                Write-Step '리소스 가져오기 (처음이거나 파일이 바뀌었을 때만)'
                & $godot --headless --path $clientDir --import | Out-File (Join-Path $clientDir '.godot\play-import.log') -Encoding utf8
                if ($LASTEXITCODE -ne 0) { throw "리소스 가져오기 실패: $($g.Client)\.godot\play-import.log 를 확인하세요." }
                Set-Content $stamp (Get-Date -Format s)
            }
        }

        # 떠 있는 창과 겹치지 않는 계정 이름 (같은 이름이면 같은 게스트라 앞 창의 접속이 끊긴다)
        $names = @(1..20 | ForEach-Object { "$account$_" } | Where-Object { $n = $_; -not ($running | Where-Object { $_.CommandLine -match "--profile=$n(\s|$)" }) } | Select-Object -First $Players)
        Write-Step "클라이언트 창 $Players 개: $($names -join ', ')"
        Add-Type -AssemblyName System.Windows.Forms
        $area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
        for ($i = 0; $i -lt $names.Count; $i++) {
            $window = ''
            if ($Players -gt 1) {
                $width = $g.Width
                if ($g.PairSize) { $window = "--resolution $($g.PairSize) "; $width = [int]$g.PairSize.Split('x')[0] }
                $x = $area.X + 20 + [int]([Math]::Max(0, $area.Width - $width - 40) * $i / ($Players - 1))
                $window += "--position $x,$($area.Y + 60) "
            }
            Start-Process $godot -ArgumentList "$pathArg $window-- --server=$url $(if ($Online) { $g.OnlineArgs })--profile=$($names[$i])"
        }

        $gate.ReleaseMutex()
        if ($started) {
            Write-Host "`n클라이언트 창을 모두 닫으면 서버도 꺼집니다. 이 창은 그대로 두세요."
            Start-Sleep -Seconds 3
            while (@(Get-Clients "--server=$url ").Count -gt 0) { Start-Sleep -Seconds 1 }
        }
    }
    finally {
        if ($started -and -not $server.HasExited) { Stop-Server $server }
    }
}

$gate = New-Object Threading.Mutex($false, 'NeoNetPlay')
try { Start-Game }
catch {
    Write-Host "`n$($_.Exception.Message)" -ForegroundColor Red
    try { $gate.ReleaseMutex() } catch { } # 준비하다 실패했으면 기다리는 다른 게임을 놓아준다
    [void](Read-Host "`nEnter 를 누르면 닫습니다")
    exit 1
}
