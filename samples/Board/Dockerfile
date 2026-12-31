# syntax=docker/dockerfile:1
# 빌드 컨텍스트는 저장소 루트:  docker build -f samples/Board/Dockerfile -t neo-board-games .
# ARM 서버용은 --platform linux/arm64 를 붙인다 (빌드 단계는 빌드하는 PC 의 CPU 로 돌아 느려지지 않는다).
#
# 실행할 때 서명 키를 꼭 준다 (없으면 켜지지 않는다). HTTPS 프록시(Caddy 등) 뒤에 두고, 볼륨 하나에 DB 와 키가 남는다:
#   docker run -e Neo__Jwt__SigningKey=<32바이트 이상 난수> -v board-games:/app/data -p 127.0.0.1:8080:8080 neo-board-games

FROM --platform=$BUILDPLATFORM node:22-alpine AS spa
WORKDIR /repo
COPY clients/ clients/
RUN cd clients && npm ci --ignore-scripts --no-audit --no-fund \
    && NEO_SPA_OUT=/spa npm run build -w @neo/board-web

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Packages.props ./
COPY build/ build/
COPY src/Directory.Build.props src/
COPY src/Framework/ src/Framework/
COPY samples/Directory.Build.props samples/
COPY samples/Shared/ProcessSpeed.cs samples/Shared/
COPY samples/Chess/Neo.Chess.Shared/ samples/Chess/Neo.Chess.Shared/
COPY samples/Board/Neo.Board.Games/ samples/Board/Neo.Board.Games/
# 요리 대전은 화면과 같은 값 · 문구 파일을 읽는다
COPY clients/apps/cook-web/rules.json clients/apps/cook-web/
COPY clients/apps/cook-web/localization/ clients/apps/cook-web/localization/
COPY samples/Board/Neo.Board.Server/ samples/Board/Neo.Board.Server/
RUN dotnet publish samples/Board/Neo.Board.Server/Neo.Board.Server.csproj \
    -c Release -o /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
RUN mkdir -p /app/data/keys && chown -R app:app /app/data

COPY --from=build /app .
COPY --from=spa /spa ./wwwroot/app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    Board__Database=/app/data/board.db \
    Board__RequireOwnSigningKey=true \
    Neo__Web__EnableSwagger=false \
    Neo__Web__DataProtectionKeysPath=/app/data/keys \
    Neo__Web__DataProtectionApplicationName=neo-board-games \
    Neo__Web__UseForwardedHeaders=true

USER app
VOLUME /app/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Neo.Board.Server.dll"]
