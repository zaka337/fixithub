using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FixItHub.Application.Models;
using FixItHub.Infrastructure;
using FixItHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace FixItHub.Tests.Api;

/// <summary>
/// Starts the real FixItHub API in memory against a throw-away SQLite database file (created from the EF Core model and filled with the
/// reproducible seed data), so the automated tests need no running container. Every factory gets its own file, deleted when the tests are done.
/// The PostgreSQL provider and the migrations are exercised separately by the Docker Compose demonstration.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string Password = "FixItHub#2026";
    public const string JwtKey = "TEST-ONLY-signing-key-for-the-fixithub-tests-0123456789";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"FixItHubTests_{Guid.NewGuid():N}.db");

    public string ConnectionString => $"Data Source={_database};Pooling=False";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Redis:ConnectionString", string.Empty); // in-process distributed cache instead of Redis
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("Jwt:AccessTokenSeconds", "600");
        builder.UseSetting("Seed:Enabled", "true");
        builder.UseSetting("Seed:DefaultPassword", Password);
    }

    /// <summary>A client that has logged in as this account (the access token is sent as "Authorization: Bearer").</summary>
    public async Task<HttpClient> SignedInAsync(string email)
    {
        var client = CreateClient();
        var login = await client.PostAsJsonAsync("api/auth/login", new LoginRequest(email, Password), Json);
        login.EnsureSuccessStatusCode();
        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>(Json))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    public async Task<TokenResponse> LoginTokensAsync(string email)
    {
        var login = await CreateClient().PostAsJsonAsync("api/auth/login", new LoginRequest(email, Password), Json);
        login.EnsureSuccessStatusCode();
        return (await login.Content.ReadFromJsonAsync<TokenResponse>(Json))!;
    }

    /// <summary>Runs code with a database context (for assertions about what is really stored).</summary>
    public async Task<T> WithDbAsync<T>(Func<FixItHubDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<FixItHubDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                using var scope = Services.CreateScope();
                scope.ServiceProvider.GetRequiredService<FixItHubDbContext>().Database.EnsureDeleted();
            }
            catch (Exception)
            {
                // best effort: the test database is disposable
            }

            try
            {
                File.Delete(_database);
            }
            catch (IOException)
            {
                // best effort
            }
        }

        base.Dispose(disposing);
    }
}

/// <summary>Helpers shared by the API tests.</summary>
internal static class ApiExtensions
{
    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;

    public static Task<HttpResponseMessage> PostJsonAsync<T>(this HttpClient client, string url, T body) =>
        client.PostAsJsonAsync(url, body, ApiFactory.Json);

    public static Task<HttpResponseMessage> PutJsonAsync<T>(this HttpClient client, string url, T body) =>
        client.PutAsJsonAsync(url, body, ApiFactory.Json);

    public static async Task<IReadOnlyList<RequestSummaryDto>> ListRequestsAsync(this HttpClient client, string query = "") =>
        await (await client.GetAsync($"api/requests{query}")).ReadAsync<List<RequestSummaryDto>>();
}

/// <summary>The accounts created by the seed routine.</summary>
internal static class Accounts
{
    public const string Coordinator = DemoDataSeeder.CoordinatorEmail;
    public const string Hassan = DemoDataSeeder.Technician1Email;   // Plumbing, Electrical
    public const string Mariam = DemoDataSeeder.Technician2Email;   // Electrical, Appliance Repair
    public const string Ayesha = DemoDataSeeder.Resident1Email;
    public const string Bilal = DemoDataSeeder.Resident2Email;
    public const string Sara = DemoDataSeeder.Resident3Email;
}
