# Karaokay API image for the Azure Container App (Slice 6a).
#
# Build from the repository root so the project references and the bundled demo tracks are in the
# context:
#   docker build -f infra/azure/api.Dockerfile -t ghcr.io/<owner>/<repo>/api:latest .
#
# The cloud profile (ASPNETCORE_ENVIRONMENT=cloud) expects MediaRoot=demo-tracks relative to the
# content root. Copying src/clients/web/public/demo-tracks to /app/demo-tracks lets the startup
# seeder populate the Songs table without serving a single media byte through the API
# (Features:EnableMediaEndpoints=false in appsettings.cloud.json).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# The whole repository is copied rather than hand-listing csproj files: the solution has eleven
# projects and central package management, and a missed project reference would only fail at
# publish time. .dockerignore keeps bin/obj/node_modules/dist out of the layer.
COPY . .

RUN dotnet publish src/apps/Karaokay.Api/Karaokay.Api.csproj \
    --configuration Release \
    --output /publish \
    --property:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# Published app (includes appsettings.cloud.json and the SQL Server migrations assembly).
COPY --from=build /publish ./

# The in-image demo library the cloud profile seeds from. No API media endpoint is enabled in the
# cloud; the browser stage streams these files from the Static Web App's static assets instead.
COPY src/clients/web/public/demo-tracks ./demo-tracks

# The base image's built-in non-root user (UID 1654). The application only reads /app; the
# container writes no durable local state (Azure SQL is the store).
ENV ASPNETCORE_ENVIRONMENT=cloud \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER app

ENTRYPOINT ["dotnet", "Karaokay.Api.dll"]
