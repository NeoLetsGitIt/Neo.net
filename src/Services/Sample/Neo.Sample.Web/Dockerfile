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
