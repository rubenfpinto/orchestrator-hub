# Hub of the Orchestrator: builds the interface and the server from source.
FROM node:24-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS server
WORKDIR /src
COPY server/Orchestrator.Contracts/ server/Orchestrator.Contracts/
COPY server/Orchestrator.Hub/ server/Orchestrator.Hub/
COPY --from=web /src/server/Orchestrator.Hub/wwwroot/ server/Orchestrator.Hub/wwwroot/
RUN dotnet publish server/Orchestrator.Hub -c Release -o /app --nologo

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=server /app ./
# The data folder belongs to the user without privileges of the image; a new volume copies this owner.
RUN mkdir /data && chown "$APP_UID" /data && chmod 700 /data
ENV Hub__DataDir=/data ASPNETCORE_HTTP_PORTS= DOTNET_EnableDiagnostics=0
USER $APP_UID
VOLUME /data
ENTRYPOINT ["dotnet", "Orchestrator.Hub.dll"]
