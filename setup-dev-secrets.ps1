# Sets the two development secrets in .NET User Secrets (stored OUTSIDE the repository, in your user profile).
# Nothing secret is committed or zipped. Run this once from the solution folder:   .\setup-dev-secrets.ps1
param(
    # The shared password of the seeded demo accounts (the README lists the accounts). Choose your own if you like.
    [string]$DemoPassword = "FixItHub#2026"
)

$project = "src/FixItHub.Presentation.Api"

# A random 48-byte signing key for the JWT access tokens.
# (this form works in Windows PowerShell 5.1 and PowerShell 7; the static GetBytes(int) overload exists only in .NET Core)
$bytes = New-Object byte[] 48
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes)
$rng.Dispose()
$key = [Convert]::ToBase64String($bytes)

dotnet user-secrets set "Jwt:Key" $key --project $project
dotnet user-secrets set "Seed:DefaultPassword" $DemoPassword --project $project

Write-Host ""
Write-Host "Secrets saved. Start the API with:  dotnet run --project $project --launch-profile http"
Write-Host "Seed accounts use the password you chose (default: $DemoPassword)."
