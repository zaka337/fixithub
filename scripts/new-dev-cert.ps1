# Creates a LOCAL development HTTPS certificate for the container (./certs/fixithub.pfx) and trusts it on this machine,
# so the MAUI client and the browser accept https://localhost:8443 WITHOUT disabling any certificate validation.
# The certs folder is git-ignored and excluded from the submission zip. Run from the solution folder:   .\scripts\new-dev-cert.ps1
param([Parameter(Mandatory)][string]$CertPassword)

New-Item -ItemType Directory -Force -Path certs | Out-Null
dotnet dev-certs https --clean
dotnet dev-certs https -ep certs/fixithub.pfx -p $CertPassword --trust
Write-Host "Created certs/fixithub.pfx. Put the same password in .env as CERT_PASSWORD."
