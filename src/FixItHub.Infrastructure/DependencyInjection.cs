using FixItHub.Application.Abstractions;
using FixItHub.Application.Assistant;
using FixItHub.Application.Caching;
using FixItHub.Infrastructure.Assistant;
using FixItHub.Infrastructure.Caching;
using FixItHub.Domain.Common;
using FixItHub.Infrastructure.Identity;
using FixItHub.Infrastructure.Persistence;
using FixItHub.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FixItHub.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers EF Core (PostgreSQL; SQLite when Database:Provider=Sqlite, used by the automated tests), Identity, the caches, the AI provider, the repositories, the Unit of Work and the token services.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
        connection = ConnectionStrings.NormalisePostgres(connection); // hosts such as Render hand out postgres://user:pass@host/db URLs

        services.TryAddSingleton(TimeProvider.System);
        var provider = configuration["Database:Provider"] ?? "Postgres";
        services.AddDbContext<FixItHubDbContext>(options =>
        {
            if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
            {
                options.UseSqlite(connection);
            }
            else
            {
                options.UseNpgsql(connection);
            }
        });

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Lockout.MaxFailedAccessAttempts = 5;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<FixItHubDbContext>();

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));

        // Repositories and the Unit of Work share the request's single DbContext, so one SaveChangesAsync is one atomic save.
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IServiceCategoryRepository, ServiceCategoryRepository>();
        services.AddScoped<ITechnicianRepository, TechnicianRepository>();
        services.AddScoped<IMaintenanceRequestRepository, MaintenanceRequestRepository>();
        services.AddScoped<IRequestQueries, RequestQueries>();
        services.AddScoped<IProcessedOperationRepository, ProcessedOperationRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IIdentityGateway, IdentityGateway>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddScoped<IConversationRepository, ConversationRepository>();
        services.AddScoped<IKnowledgeRepository, KnowledgeRepository>();

        // Caching: IMemoryCache for the category catalogue, Redis for the Coordinator summary. Expiry periods come from configuration.
        var caching = new CachingOptions();
        configuration.GetSection(CachingOptions.SectionName).Bind(caching);
        services.AddSingleton(caching);
        services.AddMemoryCache();
        services.AddSingleton<ICatalogueCache, MemoryCatalogueCache>();
        var redis = ConnectionStrings.NormaliseRedis(configuration["Redis:ConnectionString"]);
        if (string.IsNullOrWhiteSpace(redis))
        {
            services.AddDistributedMemoryCache(); // no Redis configured (unit/integration tests): same interface, in-process storage
        }
        else
        {
            services.AddStackExchangeRedisCache(options =>
            {
                // abortConnect=false + short timeouts: when Redis is down the call fails fast and the API falls back to the database.
                options.Configuration = redis;
                options.ConfigurationOptions = StackExchange.Redis.ConfigurationOptions.Parse(redis);
                options.ConfigurationOptions.AbortOnConnectFail = false;
                options.ConfigurationOptions.ConnectTimeout = 1500;
                options.ConfigurationOptions.SyncTimeout = 1500;
                options.ConfigurationOptions.AsyncTimeout = 1500;
                options.ConfigurationOptions.ConnectRetry = 1;
            });
        }

        services.AddSingleton<ISummaryCache, RedisSummaryCache>();

        // The AI provider. Credentials come from the server's environment (AI__ApiKey), never from the client.
        var ai = new AiProviderOptions();
        configuration.GetSection(AiProviderOptions.SectionName).Bind(ai);
        services.AddSingleton(ai);
        if (ai.Provider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IChatCompletionProvider, OpenAiChatCompletionProvider>();
        }
        else
        {
            services.AddSingleton<IChatCompletionProvider, OfflineChatCompletionProvider>();
        }

        var assistant = new AssistantOptions();
        configuration.GetSection(AssistantOptions.SectionName).Bind(assistant);
        services.AddSingleton(assistant);

        return services;
    }

    /// <summary>Applies the EF Core migrations, creates the three roles and (optionally) the reproducible seed data.</summary>
    public static async Task InitialiseDatabaseAsync(this IServiceProvider services, bool seedDemoData, string? seedPassword, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixItHubDbContext>();
        if (db.Database.IsSqlite())
        {
            await db.Database.EnsureCreatedAsync(cancellationToken); // automated tests: no migrations for the test provider
        }
        else
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in Roles.All.Where(role => !roles.RoleExistsAsync(role).GetAwaiter().GetResult()))
        {
            await roles.CreateAsync(new IdentityRole(role));
        }

        if (seedDemoData && !string.IsNullOrWhiteSpace(seedPassword))
        {
            await DemoDataSeeder.SeedAsync(scope.ServiceProvider, seedPassword, cancellationToken);
        }

        // The knowledge base is reference data: it is seeded on its own so an existing database also gets it.
        if (seedDemoData)
        {
            await DemoDataSeeder.SeedKnowledgeAsync(db, cancellationToken);
        }
    }
}
