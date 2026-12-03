FROM node:24-bookworm-slim AS frontend
WORKDIR /web
COPY web/package*.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/LedgerCore.Api/LedgerCore.Api.csproj LedgerCore.Api/
RUN dotnet restore LedgerCore.Api
COPY src/LedgerCore.Api/ LedgerCore.Api/
COPY --from=frontend /web/dist/ LedgerCore.Api/wwwroot/
RUN dotnet publish LedgerCore.Api -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "LedgerCore.Api.dll"]
