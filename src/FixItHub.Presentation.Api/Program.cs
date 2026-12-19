using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using FixItHub.Application.Services;
using FixItHub.Domain.Common;
using FixItHub.Infrastructure;
using FixItHub.Presentation.Api.Endpoints;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Composition root of the API: the only place that wires the layers together (Dependency Inversion).
builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration);

// Enums travel as readable text ("Submitted", "High") in both directions.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// ---- Authentication: JWT bearer. Every incoming token must have a valid signature, issuer, audience and lifetime. ----
var jwtKey = builder.Configuration["Jwt:Key"] ?? string.Empty;
if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException(
        "Set Jwt:Key to a value at least 32 bytes long (User Secrets or an environment variable). See the README, section 'Setup'.");
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(5),
            NameClaimType = ClaimTypes.Email,
            RoleClaimType = ClaimTypes.Role,
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Roles.Coordinator, policy => policy.RequireRole(Roles.Coordinator))
    .AddPolicy(Roles.Technician, policy => policy.RequireRole(Roles.Technician))
    .AddPolicy(Roles.Resident, policy => policy.RequireRole(Roles.Resident));

var app = builder.Build();

// Apply migrations, create the roles and (when Seed:Enabled is true) the reproducible demo data.
await app.Services.InitialiseDatabaseAsync(
    app.Configuration.GetValue<bool>("Seed:Enabled"), app.Configuration["Seed:DefaultPassword"]);

app.UseAuthentication();
app.UseAuthorization();

app.MapOperationsEndpoints();
app.MapAuthEndpoints();
app.MapCategoryEndpoints();
app.MapTechnicianEndpoints();
app.MapRequestEndpoints();
app.MapReportEndpoints();
app.MapSyncEndpoints();
app.MapAssistantEndpoints();

app.Run();

/// <summary>Makes the entry point visible to WebApplicationFactory in the integration tests.</summary>
public partial class Program;
