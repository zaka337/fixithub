# syntax=docker/dockerfile:1
# Build context is the REPOSITORY ROOT (see docker-compose.yml):  docker build -f src/FixItHub.Presentation.Api/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first (cached layer): only the files that describe packages and projects.
COPY global.json ./
COPY src/Directory.Build.props src/Directory.Packages.props src/
COPY src/FixItHub.Domain/FixItHub.Domain.csproj src/FixItHub.Domain/
COPY src/FixItHub.Application/FixItHub.Application.csproj src/FixItHub.Application/
COPY src/FixItHub.Infrastructure/FixItHub.Infrastructure.csproj src/FixItHub.Infrastructure/
COPY src/FixItHub.Presentation.Api/FixItHub.Presentation.Api.csproj src/FixItHub.Presentation.Api/
RUN dotnet restore src/FixItHub.Presentation.Api/FixItHub.Presentation.Api.csproj
COPY src/FixItHub.Domain src/FixItHub.Domain
COPY src/FixItHub.Application src/FixItHub.Application
COPY src/FixItHub.Infrastructure src/FixItHub.Infrastructure
COPY src/FixItHub.Presentation.Api src/FixItHub.Presentation.Api
RUN dotnet publish src/FixItHub.Presentation.Api/FixItHub.Presentation.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
# Never run as root. The container listens on 8443 (HTTPS, certificate mounted at run time) and 8080 (plain HTTP, only for the in-container health probe: it is not published).
RUN useradd --no-create-home --uid 10001 fixithub
USER fixithub
ENV ASPNETCORE_ENVIRONMENT=Docker \
    ASPNETCORE_URLS="https://+:8443;http://+:8080"
EXPOSE 8443
HEALTHCHECK --interval=15s --timeout=5s --start-period=40s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/ready HTTP/1.0\\r\\n\\r\\n' >&3 && grep -q ' 200 ' <&3"]
ENTRYPOINT ["dotnet", "FixItHub.Presentation.Api.dll"]
