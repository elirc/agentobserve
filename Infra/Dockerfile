FROM node:22-bookworm-slim AS ui
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Telemetry/Telemetry.csproj Telemetry/
COPY Infra/Infra.csproj Infra/
COPY Server/Server.csproj Server/
RUN dotnet restore Server/Server.csproj -r linux-x64
COPY Telemetry/ Telemetry/
COPY Infra/*.cs Infra/
COPY Infra/deploy/*.sql Infra/deploy/
COPY Labs/cases.json Labs/
COPY Labs/*.md Labs/
COPY Server/ Server/
COPY --from=ui /src/Server/wwwroot/ Server/wwwroot/
RUN dotnet publish Server/Server.csproj -c Release -r linux-x64 --self-contained false --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_URLS=http://+:5080
ENV PULSE_DATA=/tmp/pulse
USER $APP_UID
EXPOSE 5080
ENTRYPOINT ["dotnet", "Server.dll"]
