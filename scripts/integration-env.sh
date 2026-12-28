#!/usr/bin/env bash
# docker compose 의 인프라에 붙는 통합 테스트용 환경 변수.  사용:  source scripts/integration-env.sh
# (.env 값을 읽어 연결 문자열을 만든다)
set -a
[ -f .env ] && . ./.env || . ./.env.example
set +a

export NEO_IT_SQLSERVER="Server=localhost,1433;User Id=sa;Password=${SQL_SA_PASSWORD};TrustServerCertificate=True"
export NEO_IT_MARIADB="Server=localhost;Port=3306;User=root;Password=${MARIADB_ROOT_PASSWORD}"
export NEO_IT_POSTGRES="Host=localhost;Port=5432;Username=postgres;Password=${POSTGRES_PASSWORD}"
export NEO_IT_POSTGRESQL="${NEO_IT_POSTGRES}"   # Neo.Config.Tests 가 쓰는 이름
export NEO_IT_MYSQL="Server=localhost;Port=3307;User=root;Password=${MYSQL_ROOT_PASSWORD}"
export NEO_IT_REDIS="localhost:6379"
export NEO_IT_RABBITMQ="amqp://${RABBITMQ_USER}:${RABBITMQ_PASSWORD}@localhost:5672/"
export NEO_IT_S3_URL="http://localhost:9000"
export NEO_IT_S3_ACCESS_KEY="${MINIO_ROOT_USER}"
export NEO_IT_S3_SECRET_KEY="${MINIO_ROOT_PASSWORD}"
export NEO_IT_AZURITE="UseDevelopmentStorage=true"
export NEO_IT_SMTP_HOST="localhost"
export NEO_IT_SMTP_PORT="1025"
export NEO_IT_MAILPIT_API="http://localhost:8025/"
echo "통합 테스트 환경 변수를 설정했습니다."
