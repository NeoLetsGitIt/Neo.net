# CommonDB 배포 + 스모크 테스트 (PostgreSQL / MySQL / MariaDB)
#
#   ./database/scripts/verify.ps1 -Engine PostgreSql
#   ./database/scripts/verify.ps1 -Engine MySql   -Database commondb_verify
#   ./database/scripts/verify.ps1 -Engine MariaDB -Port 3307 -ListOnly
#   ./database/scripts/verify.ps1 -Engine All
#
# 하는 일
#   1) DbUp 실행기(database/CommonDB.<Engine>)로 배포  (migrations -> programmable)
#   2) test/config_smoke.sql 을 psql / mysql / mariadb 클라이언트로 실행 (오류가 나면 실패)
#
# 비밀번호는 출력하지 않는다. 찾는 순서
#   PostgreSQL : 환경 변수 PGPASSWORD -> %APPDATA%\postgresql\pgpass.conf (Npgsql/psql 이 직접 읽음)
#   MySQL/MariaDB : -ClientConfig 로 준 client.cnf ([client] password=) -> 환경 변수 COMMONDB_DB_PASSWORD
# 클라이언트 실행 파일은 PATH 에서 찾고, 없으면 -ClientPath 로 지정한다.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('PostgreSql', 'MySql', 'MariaDB', 'All')][string]$Engine,
    [string]$Database = 'commondb_verify',
    [string]$HostName = 'localhost',
    [int]$Port,
    [string]$User,
    [string]$ClientPath,      # psql.exe / mysql.exe / mariadb.exe 경로 (PATH 에 없을 때)
    [string]$ClientConfig,    # MySQL/MariaDB client.cnf 경로
    [switch]$ListOnly,        # 배포하지 않고 실행할 스크립트만 보여 준다
    [switch]$SkipSmoke
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false   # 클라이언트가 내보내는 UTF-8 출력을 그대로 읽는다
$dbRoot = Split-Path $PSScriptRoot -Parent

if ($Engine -eq 'All') {
    $failed = @()
    foreach ($e in 'PostgreSql', 'MySql', 'MariaDB') {
        & $PSCommandPath -Engine $e -Database $Database -HostName $HostName -ListOnly:$ListOnly -SkipSmoke:$SkipSmoke
        if ($LASTEXITCODE -ne 0) { $failed += $e }
    }
    if ($failed) { Write-Host "실패: $($failed -join ', ')" -ForegroundColor Red; exit 1 }
    Write-Host '모든 엔진 통과' -ForegroundColor Green; exit 0
}

# 로컬 ZIP 설치 기본 위치 (README 참고). 없으면 PATH 에서 찾는다.
$local = Join-Path $env:LOCALAPPDATA 'Programs'
$spec = @{
    PostgreSql = @{ Project = 'CommonDB.PostgreSQL'; Port = 5432; User = 'postgres'; Exe = 'psql.exe'
                    Default = Join-Path $local 'pg17\pgsql\bin\psql.exe'; EnvVar = 'COMMONDB_PG' }
    MySql      = @{ Project = 'CommonDB.MySql'; Port = 3306; User = 'root'; Exe = 'mysql.exe'
                    Default = (Get-ChildItem (Join-Path $local 'mysql84') -Filter mysql.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
                    Cnf = Join-Path $local 'mysql84\client.cnf'; EnvVar = 'COMMONDB_MYSQL' }
    MariaDB    = @{ Project = 'CommonDB.MariaDB'; Port = 3307; User = 'root'; Exe = 'mariadb.exe'
                    Default = (Get-ChildItem (Join-Path $local 'mariadb114') -Filter mariadb.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
                    Cnf = Join-Path $local 'mariadb114\client.cnf'; EnvVar = 'COMMONDB_MARIADB' }
}[$Engine]

if (-not $Port) { $Port = $spec.Port }
if (-not $User) { $User = $spec.User }
if (-not $ClientPath) {
    $cmd = Get-Command $spec.Exe -ErrorAction SilentlyContinue
    $ClientPath = if ($cmd) { $cmd.Source } elseif ($spec.Default -and (Test-Path $spec.Default)) { $spec.Default } else { $null }
}
if (-not $ClientConfig -and $spec.Cnf -and (Test-Path $spec.Cnf)) { $ClientConfig = $spec.Cnf }

function Get-CnfPassword([string]$path) {
    if (-not $path -or -not (Test-Path $path)) { return $null }
    $section = ''
    foreach ($line in Get-Content $path) {
        if ($line -match '^\s*\[(.+)\]\s*$') { $section = $Matches[1]; continue }
        if ($section -eq 'client' -and $line -match '^\s*password\s*=\s*(.*?)\s*$') { return $Matches[1].Trim('"', "'") }
    }
    $null
}

Write-Host "== $Engine  ($HostName`:$Port / $Database)" -ForegroundColor Cyan

# --- 연결 문자열 (화면에 쓰지 않는다) ---
switch ($Engine) {
    'PostgreSql' {
        $cs = "Host=$HostName;Port=$Port;Database=$Database;Username=$User"
        if ($env:PGPASSWORD) { $cs += ";Password=$env:PGPASSWORD" }   # 없으면 Npgsql 이 pgpass.conf 를 읽는다
    }
    default {
        $pw = Get-CnfPassword $ClientConfig
        if (-not $pw) { $pw = $env:COMMONDB_DB_PASSWORD }
        if (-not $pw) { throw "비밀번호를 찾지 못했습니다 (-ClientConfig 또는 환경 변수 COMMONDB_DB_PASSWORD)." }
        $cs = "Server=$HostName;Port=$Port;Database=$Database;Uid=$User;Pwd=$pw;SslMode=None"
        if ($Engine -eq 'MySql') { $cs += ';AllowPublicKeyRetrieval=true' }
    }
}

# --- 1) DbUp 배포. 연결 문자열은 인자 대신 환경 변수로 넘겨 프로세스 목록에 남지 않게 한다 ---
$project = Join-Path $dbRoot "$($spec.Project)\$($spec.Project).csproj"
$old = [Environment]::GetEnvironmentVariable($spec.EnvVar)
[Environment]::SetEnvironmentVariable($spec.EnvVar, $cs)
try {
    $runArgs = @('run', '--project', $project, '--')
    if ($ListOnly) { $runArgs += '--list' }
    & dotnet @runArgs
    if ($LASTEXITCODE -ne 0) { Write-Host "배포 실패 ($Engine)" -ForegroundColor Red; exit 1 }
} finally {
    [Environment]::SetEnvironmentVariable($spec.EnvVar, $old)
}
if ($ListOnly -or $SkipSmoke) { exit 0 }

# --- 2) 스모크 테스트 ---
if (-not $ClientPath) { Write-Host "$($spec.Exe) 를 찾지 못해 스모크 테스트를 건너뜁니다 (-ClientPath)." -ForegroundColor Yellow; exit 1 }
$smoke = Join-Path $dbRoot "$($spec.Project)\test\config_smoke.sql"
if ($Engine -eq 'PostgreSql') {
    $env:PGCLIENTENCODING = 'UTF8'
    & $ClientPath -h $HostName -p $Port -U $User -d $Database -X -q -v ON_ERROR_STOP=1 -f $smoke
} else {
    # --defaults-extra-file 은 첫 번째 인자여야 한다. 파일이 없으면 MYSQL_PWD 로 넘긴다.
    $cliArgs = @()
    if ($ClientConfig) { $cliArgs += "--defaults-extra-file=$ClientConfig" } else { $env:MYSQL_PWD = $pw }
    # PowerShell 파이프는 인코딩을 바꾸고 --execute=source 는 오류에도 계속 진행하므로,
    # cmd 의 < 리디렉션으로 파일 바이트를 그대로 넘긴다 (배치 모드는 첫 오류에서 멈추고 1 을 돌려준다).
    $cliArgs += @("--host=$HostName", "--port=$Port", "--user=$User", '--default-character-set=utf8mb4', '--table', $Database)
    $line = '"{0}" {1} < "{2}"' -f $ClientPath, (($cliArgs | ForEach-Object { "`"$_`"" }) -join ' '), $smoke
    try { cmd /d /s /c "`"$line`"" } finally { Remove-Item Env:MYSQL_PWD -ErrorAction SilentlyContinue }
}
if ($LASTEXITCODE -ne 0) { Write-Host "스모크 테스트 실패 ($Engine)" -ForegroundColor Red; exit 1 }
Write-Host "$Engine 통과" -ForegroundColor Green
exit 0
