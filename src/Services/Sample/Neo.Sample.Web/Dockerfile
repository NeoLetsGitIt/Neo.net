# syntax=docker/dockerfile:1
# 빌드 컨텍스트는 저장소 루트:  docker build -f src/Services/Sample/Neo.Sample.Web/Dockerfile -t neo-sample-web .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Packages.props ./
COPY build/ build/
COPY src/Directory.Build.props src/
COPY src/Framework/ src/Framework/
COPY src/Services/Sample/ src/Services/Sample/
RUN dotnet restore src/Services/Sample/Neo.Sample.Web/Neo.Sample.Web.csproj

RUN dotnet publish src/Services/Sample/Neo.Sample.Web/Neo.Sample.Web.csproj \
    -c Release -o /app --no-restore -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

# OS 보안 업데이트: 베이스 이미지가 다시 나오기 전에 고쳐진 Ubuntu 패키지를 반영한다 (Release 의 Trivy 스캔이 막는 것 방지).
# Release 는 이 단계(final)를 캐시 없이 빌드하므로 매번 최신 패키지를 받는다.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

RUN mkdir -p /app/keys /app/App_Data && chown -R app:app /app/keys /app/App_Data

COPY --from=build /app .

ENV ASPNETCORE_HTTP_PORTS=8080 \
    Neo__Web__DataProtectionKeysPath=/app/keys \
    Neo__Web__DataProtectionApplicationName=neo-sample \
    Neo__Web__UseForwardedHeaders=true

USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Neo.Sample.Web.dll"]
