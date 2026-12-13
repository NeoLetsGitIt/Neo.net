# docker compose 의 인프라에 붙는 통합 테스트용 환경 변수.  사용:  . ./scripts/integration-env.ps1
$envFile = if (Test-Path .env) { ".env" } else { ".env.example" }
$values = @{}
Get-Content $envFile | Where-Object { $_ -match '^\s*([A-Z_]+)=(.*)$' } | ForEach-Object {
    $values[$Matches[1]] = $Matches[2]
}

$env:NEO_IT_SQLSERVER = "Server=localhost,1433;User Id=sa;Password=$($values.SQL_SA_PASSWORD);TrustServerCertificate=True"
$env:NEO_IT_MARIADB = "Server=localhost;Port=3306;User=root;Password=$($values.MARIADB_ROOT_PASSWORD)"
$env:NEO_IT_POSTGRES = "Host=localhost;Port=5432;Username=postgres;Password=$($values.POSTGRES_PASSWORD)"
$env:NEO_IT_MYSQL = "Server=localhost;Port=3307;User=root;Password=$($values.MYSQL_ROOT_PASSWORD)"
$env:NEO_IT_REDIS = "localhost:6379"
$env:NEO_IT_RABBITMQ = "amqp://$($values.RABBITMQ_USER):$($values.RABBITMQ_PASSWORD)@localhost:5672/"
$env:NEO_IT_S3_URL = "http://localhost:9000"
$env:NEO_IT_S3_ACCESS_KEY = $values.MINIO_ROOT_USER
$env:NEO_IT_S3_SECRET_KEY = $values.MINIO_ROOT_PASSWORD
$env:NEO_IT_AZURITE = "UseDevelopmentStorage=true"
$env:NEO_IT_SMTP_HOST = "localhost"
$env:NEO_IT_SMTP_PORT = "1025"
$env:NEO_IT_MAILPIT_API = "http://localhost:8025/"
Write-Host "통합 테스트 환경 변수를 설정했습니다 ($envFile)."
