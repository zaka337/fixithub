# Azure deployment (backend)

Status: **prepared, not executed** from this computer (the `az` CLI is not installed and a subscription is the student's own). Every command below is complete except the placeholders in `<angle brackets>`.

Target: Azure App Service (Linux, container) + Azure Database for PostgreSQL Flexible Server + Azure Cache for Redis.

```powershell
az login
az group create -n fixithub-rg -l westeurope
az postgres flexible-server create -g fixithub-rg -n <pg-name> -u fixithub -p "<strong password>" --sku-name Standard_B1ms --tier Burstable --version 17 --public-access 0.0.0.0
az postgres flexible-server db create -g fixithub-rg -s <pg-name> -d fixithub
az redis create -g fixithub-rg -n <redis-name> --sku Basic --vm-size c0 --location westeurope
az acr create -g fixithub-rg -n <acrname> --sku Basic
az acr build -r <acrname> -t fixithub-api:1 -f src/FixItHub.Presentation.Api/Dockerfile .
az appservice plan create -g fixithub-rg -n fixithub-plan --is-linux --sku B1
az webapp create -g fixithub-rg -p fixithub-plan -n <app-name> --deployment-container-image-name <acrname>.azurecr.io/fixithub-api:1
```

Settings (secrets are App Settings, never files; Azure terminates TLS, so the container serves plain HTTP on 8080):

```powershell
az webapp config appsettings set -g fixithub-rg -n <app-name> --settings `
  ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=http://+:8080 WEBSITES_PORT=8080 `
  "ConnectionStrings__DefaultConnection=Host=<pg-name>.postgres.database.azure.com;Port=5432;Database=fixithub;Username=fixithub;Password=<pg password>;Ssl Mode=Require" `
  "Redis__ConnectionString=<redis-name>.redis.cache.windows.net:6380,password=<redis key>,ssl=True,abortConnect=False" `
  "Jwt__Key=<random 48-byte key>" "AI__Provider=OpenAI" "AI__ApiKey=<provider key>" `
  Seed__Enabled=true "Seed__DefaultPassword=<demo password>"
az webapp config set -g fixithub-rg -n <app-name> --generic-configurations '{\"healthCheckPath\": \"/health/ready\"}'
az webapp update -g fixithub-rg -n <app-name> --https-only true
```

`Seed__Enabled=true` only for the first start (the demo data); set it to `false` afterwards (`appsettings.Production.json` defaults to false). The API runs the EF migrations at start.

Verify: `curl.exe https://<app-name>.azurewebsites.net/health/ready` returns `{"status":"ready"}`. Then set `apiBaseUrl` in `src/FixItHub.Presentation.Client/Config/clientsettings.Azure.json` and rebuild the client (Release builds use the Azure environment by default).
