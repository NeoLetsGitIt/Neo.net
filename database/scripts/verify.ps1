# CommonDB 배포 + 스모크 테스트 (PostgreSQL / MySQL / MariaDB)
#
#   ./database/scripts/verify.ps1 -Engine PostgreSql
#   ./database/scripts/verify.ps1 -Engine MySql   -Database commondb_verify
#   ./database/scripts/verify.ps1 -Engine MariaDB -Port 3307 -ListOnly
#   ./database/scripts/verify.ps1 -Engine All -SchemaCheck -Test
#   ./database/scripts/verify.ps1 -Engine PostgreSql -NewMigration config_comments
#
# 하는 일
#   1) DbUp 실행기(database/CommonDB.<Engine>)로 배포  (migrations -> programmable)
#   2) test/config_smoke.sql 을 psql / mysql / mariadb 클라이언트로 실행 (오류가 나면 실패)
#   3) -SchemaCheck : migrations/ 를 적용한 결과와 schema/ (생성기 출력) 가 같은지 Atlas 로 확인 (다르면 차이를 보여 주고 실패)
#   4) -Test        : tests/Framework/Neo.Config.Tests 의 이 엔진 통합 테스트 (생성 CRUD · 손으로 쓴 프로시저 → 엔드포인트)
#   -NewMigration <이름> : 배포 전에 schema/ 와의 차이를 migrations/<시각>_<이름>.sql 로 만든다 (atlas migrate diff — 검토 후 커밋)
#
# 비밀번호는 출력하지 않고 명령줄에도 넣지 않는다 (DbUp · Atlas · dotnet test 에는 환경 변수로 넘긴다). 찾는 순서
#   PostgreSQL : 환경 변수 PGPASSWORD -> %APPDATA%\postgresql\pgpass.conf
#   MySQL/MariaDB : -ClientConfig 로 준 client.cnf ([client] password=) -> 환경 변수 COMMONDB_DB_PASSWORD
# PostgreSQL 포트 기본값은 환경 변수 PGPORT, 없으면 5432.
# 클라이언트 실행 파일은 PATH 에서 찾고, 없으면 -ClientPath 로 지정한다. Atlas 는 PATH 또는 %LOCALAPPDATA%\Programs\atlas\atlas.exe.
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
    [switch]$SkipSmoke,
    [switch]$SchemaCheck,     # migrations/ ≡ schema/ 확인 (Atlas)
    [string]$NewMigration,    # schema/ 와의 차이로 새 마이그레이션 생성 (Atlas)
    [switch]$Test             # Neo.Config.Tests 의 이 엔진 통합 테스트
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false   # 클라이언트가 내보내는 UTF-8 출력을 그대로 읽는다
$dbRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $dbRoot -Parent

if ($Engine -eq 'All') {
    $failed = @()
    foreach ($e in 'PostgreSql', 'MySql', 'MariaDB') {
        & $PSCommandPath -Engine $e -Database $Database -HostName $HostName -ListOnly:$ListOnly -SkipSmoke:$SkipSmoke -SchemaCheck:$SchemaCheck -Test:$Test
        if ($LASTEXITCODE -ne 0) { $failed += $e }
    }
    if ($failed) { Write-Host "실패: $($failed -join ', ')" -ForegroundColor Red; exit 1 }
    Write-Host '모든 엔진 통과' -ForegroundColor Green; exit 0
}

# 로컬 ZIP 설치 기본 위치 (README 참고). 없으면 PATH 에서 찾는다.
$local = Join-Path $env:LOCALAPPDATA 'Programs'
$spec = @{
    PostgreSql = @{ Project = 'CommonDB.PostgreSQL'; Port = $(if ($env:PGPORT) { [int]$env:PGPORT } else { 5432 }); User = 'postgres'; Exe = 'psql.exe'
                    Default = Join-Path $local 'pg17\pgsql\bin\psql.exe'; EnvVar = 'COMMONDB_PG'; TestVar = 'NEO_IT_POSTGRESQL'; Scheme = 'postgres' }
    MySql      = @{ Project = 'CommonDB.MySql'; Port = 3306; User = 'root'; Exe = 'mysql.exe'
                    Default = (Get-ChildItem (Join-Path $local 'mysql84') -Filter mysql.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
                    Cnf = Join-Path $local 'mysql84\client.cnf'; EnvVar = 'COMMONDB_MYSQL'; TestVar = 'NEO_IT_MYSQL'; Scheme = 'mysql' }
    MariaDB    = @{ Project = 'CommonDB.MariaDB'; Port = 3307; User = 'root'; Exe = 'mariadb.exe'
                    Default = (Get-ChildItem (Join-Path $local 'mariadb114') -Filter mariadb.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
                    Cnf = Join-Path $local 'mariadb114\client.cnf'; EnvVar = 'COMMONDB_MARIADB'; TestVar = 'NEO_IT_MARIADB'; Scheme = 'maria' }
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

# pgpass.conf (host:port:database:user:password, * 는 아무 값) 에서 비밀번호를 찾는다
function Get-PgPassword([string]$h, [int]$p, [string]$db, [string]$u) {
    if ($env:PGPASSWORD) { return $env:PGPASSWORD }
    $path = if ($env:PGPASSFILE) { $env:PGPASSFILE } else { Join-Path $env:APPDATA 'postgresql\pgpass.conf' }
    if (-not (Test-Path $path)) { return $null }
    foreach ($line in Get-Content $path) {
        if ($line -match '^\s*(#|$)') { continue }
        $f = [regex]::Split($line, '(?<!\\):') | ForEach-Object { $_ -replace '\\(.)', '$1' }
        if ($f.Count -lt 5) { continue }
        if (($f[0] -in '*', $h) -and ($f[1] -in '*', "$p") -and ($f[2] -in '*', $db) -and ($f[3] -in '*', $u)) { return ($f[4..($f.Count - 1)] -join ':') }
    }
    $null
}

Write-Host "== $Engine  ($HostName`:$Port / $Database)" -ForegroundColor Cyan

# --- 연결 문자열 (화면에 쓰지 않는다) ---
switch ($Engine) {
    'PostgreSql' {
        $cs = "Host=$HostName;Port=$Port;Database=$Database;Username=$User"
        if ($env:PGPASSWORD) { $cs += ";Password=$env:PGPASSWORD" }   # 없으면 Npgsql 이 pgpass.conf 를 읽는다
        $pw = Get-PgPassword $HostName $Port '*' $User                  # Atlas URL 용 (화면에 쓰지 않는다)
    }
    default {
        $pw = Get-CnfPassword $ClientConfig
        if (-not $pw) { $pw = $env:COMMONDB_DB_PASSWORD }
        if (-not $pw) { throw "비밀번호를 찾지 못했습니다 (-ClientConfig 또는 환경 변수 COMMONDB_DB_PASSWORD)." }
        $cs = "Server=$HostName;Port=$Port;Database=$Database;Uid=$User;Pwd=$pw;SslMode=None"
        if ($Engine -eq 'MySql') { $cs += ';AllowPublicKeyRetrieval=true' }
    }
}

# --- Atlas (schema/ ≡ migrations/ 확인 · 새 마이그레이션) — 비교용 빈 DB 를 만들고 끝나면 지운다 ---
$projectDir = Join-Path $dbRoot $spec.Project
function Invoke-Client([string]$sql) {
    if ($Engine -eq 'PostgreSql') {
        $env:PGOPTIONS = '-c client_min_messages=warning'   # "does not exist, skipping" NOTICE 를 숨긴다
        try { & $ClientPath -h $HostName -p $Port -U $User -d postgres -X -q -v ON_ERROR_STOP=1 -c $sql } finally { Remove-Item Env:PGOPTIONS -ErrorAction SilentlyContinue }
    } else {
        $a = @(); if ($ClientConfig) { $a += "--defaults-extra-file=$ClientConfig" } else { $env:MYSQL_PWD = $pw }
        try { & $ClientPath @a "--host=$HostName" "--port=$Port" "--user=$User" -e $sql } finally { Remove-Item Env:MYSQL_PWD -ErrorAction SilentlyContinue }
    }
    if ($LASTEXITCODE -ne 0) { throw "클라이언트 실행 실패: $sql" }
}
function Invoke-Atlas([string[]]$atlasArgs) {
    $atlas = (Get-Command atlas -ErrorAction SilentlyContinue).Source
    if (-not $atlas) { $atlas = Join-Path $local 'atlas\atlas.exe' }
    if (-not (Test-Path $atlas)) { throw 'atlas 를 찾지 못했습니다 (PATH 또는 %LOCALAPPDATA%\Programs\atlas\atlas.exe).' }
    if (-not $pw) { throw 'Atlas 비교용 DB 비밀번호를 찾지 못했습니다.' }
    $devDb = "$($Database)_atlas_dev"
    $dev = '{0}://{1}:{2}@{3}:{4}/{5}' -f $spec.Scheme, $User, [uri]::EscapeDataString($pw), $HostName, $Port, $devDb
    if ($Engine -eq 'PostgreSql') { $dev += '?sslmode=disable&search_path=public' }
    Invoke-Client "DROP DATABASE IF EXISTS $devDb"
    Invoke-Client "CREATE DATABASE $devDb"
    $old = $env:ATLAS_DEV_URL
    $env:ATLAS_DEV_URL = $dev   # atlas.hcl 의 env "dev" 가 읽는다 — 명령줄에 비밀번호를 넣지 않는다
    Push-Location $projectDir
    # Windows PowerShell 은 Stop 일 때 네이티브 stderr 를 오류로 바꾸므로 잠시 Continue 로
    $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = (& $atlas @atlasArgs 2>&1 | ForEach-Object { "$_" }) -join "`n"; $code = $LASTEXITCODE }
    finally {
        $ErrorActionPreference = $eap
        Pop-Location
        $env:ATLAS_DEV_URL = $old
        Invoke-Client "DROP DATABASE IF EXISTS $devDb"
    }
    [pscustomobject]@{ Output = $out.Trim(); ExitCode = $code }
}

if ($NewMigration) {
    $r = Invoke-Atlas @('migrate', 'diff', $NewMigration, '--env', 'dev')
    Write-Host $r.Output
    if ($r.ExitCode -ne 0) { Write-Host "마이그레이션 생성 실패 ($Engine)" -ForegroundColor Red; exit 1 }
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
if ($ListOnly) { exit 0 }

# --- 2) 스모크 테스트 ---
if (-not $SkipSmoke) {
    if (-not $ClientPath) { Write-Host "$($spec.Exe) 를 찾지 못해 스모크 테스트를 할 수 없습니다 (-ClientPath)." -ForegroundColor Yellow; exit 1 }
    $smoke = Join-Path $projectDir 'test\config_smoke.sql'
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
}

# --- 3) migrations/ ≡ schema/ (생성기 출력) ---
if ($SchemaCheck) {
    $r = Invoke-Atlas @('schema', 'diff', '--env', 'dev', '--from', 'file://migrations', '--to', 'file://schema')
    if ($r.ExitCode -ne 0 -or $r.Output -notmatch 'synced') {
        Write-Host $r.Output
        Write-Host "migrations/ 와 schema/ 가 다릅니다 ($Engine) — -NewMigration <이름> 으로 마이그레이션을 만드세요." -ForegroundColor Red
        exit 1
    }
    Write-Host 'migrations/ ≡ schema/' -ForegroundColor Green
}

# --- 4) 통합 테스트 (Neo.Config.Tests: 테스트가 임시 DB 를 만들고 지운다 — 서버 수준 연결 문자열을 환경 변수로) ---
if ($Test) {
    $serverCs = if ($Engine -eq 'PostgreSql') { $cs -replace "Database=$Database", 'Database=postgres' } else { $cs -replace "Database=$Database;", '' }
    $old = [Environment]::GetEnvironmentVariable($spec.TestVar)
    [Environment]::SetEnvironmentVariable($spec.TestVar, $serverCs)
    try {
        $filter = "FullyQualifiedName~Config$($Engine -replace 'MariaDB', 'MariaDb')Tests"
        & dotnet test (Join-Path $repoRoot 'tests\Framework\Neo.Config.Tests') --filter $filter --nologo -v q
        if ($LASTEXITCODE -ne 0) { Write-Host "통합 테스트 실패 ($Engine)" -ForegroundColor Red; exit 1 }
    } finally {
        [Environment]::SetEnvironmentVariable($spec.TestVar, $old)
    }
}

Write-Host "$Engine 통과" -ForegroundColor Green
exit 0
