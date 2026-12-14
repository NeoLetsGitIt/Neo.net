# syntax=docker/dockerfile:1
# 빌드 컨텍스트는 저장소 루트:  docker build -f src/Services/Starter/Neo.Starter.Web/Dockerfile -t neo-starter-web .
#if (!frameworkSource)
# Neo.net 패키지(GitHub Packages)를 받으려면 토큰이 필요하다. 이미지에 남지 않도록 secret 으로 넘긴다:
#   docker build --secret id=neo_packages_token,env=NEO_PACKAGES_TOKEN -f ... .
#endif
#if (useReact)

# 0) React 화면 빌드 → wwwroot/app (서버가 /app 에서 제공)
FROM node:22-alpine AS spa
WORKDIR /repo
COPY clients/ clients/
# 화면 문구 카탈로그는 .NET 프로젝트에 있다
COPY src/Services/Starter/Neo.Starter.Contracts/Localization/ src/Services/Starter/Neo.Starter.Contracts/Localization/
#if (frameworkSource)
RUN cd clients && npm ci --ignore-scripts --no-audit --no-fund \
    && NEO_SPA_OUT=/spa npm run build -w @neo/starter-web
#else
RUN --mount=type=secret,id=neo_packages_token,env=NEO_PACKAGES_TOKEN \
    cd clients && npm ci --ignore-scripts --no-audit --no-fund \
    && NEO_SPA_OUT=/spa npm run build -w @neo/starter-web
#endif
#endif

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# 1) 복원에 필요한 파일만 먼저 복사해 패키지 복원 레이어를 캐시한다
#if (frameworkSource)
COPY Directory.Packages.props ./
COPY build/ build/
COPY src/Directory.Build.props src/
COPY src/Framework/ src/Framework/
COPY src/Services/Starter/ src/Services/Starter/
RUN dotnet restore src/Services/Starter/Neo.Starter.Web/Neo.Starter.Web.csproj
#else
COPY Directory.Packages.props nuget.config ./
COPY build/ build/
COPY src/Directory.Build.props src/
COPY src/Services/Starter/ src/Services/Starter/
RUN --mount=type=secret,id=neo_packages_token,env=NEO_PACKAGES_TOKEN \
    dotnet restore src/Services/Starter/Neo.Starter.Web/Neo.Starter.Web.csproj
#endif

# 2) 게시
RUN dotnet publish src/Services/Starter/Neo.Starter.Web/Neo.Starter.Web.csproj \
    -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

# OS 보안 업데이트: 베이스 이미지가 다시 나오기 전에 고쳐진 Ubuntu 패키지를 반영한다 (Release 의 Trivy 스캔이 막는 것 방지).
# Release 는 이 단계(final)를 캐시 없이 빌드하므로 매번 최신 패키지를 받는다.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

# 비루트 사용자(app)가 쓸 수 있는 디렉터리: 데이터 보호 키, 로그
RUN mkdir -p /app/keys /app/logs && chown -R app:app /app/keys /app/logs

COPY --from=build /app .
#if (useReact)
COPY --from=spa /spa ./wwwroot/app
#endif

ENV ASPNETCORE_HTTP_PORTS=8080 \
    Neo__Web__DataProtectionKeysPath=/app/keys \
    Neo__Web__DataProtectionApplicationName=neo-starter \
    Neo__Web__UseForwardedHeaders=true

USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Neo.Starter.Web.dll"]
