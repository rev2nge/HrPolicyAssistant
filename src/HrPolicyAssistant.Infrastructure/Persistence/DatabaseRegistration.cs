using Azure.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HrPolicyAssistant.Infrastructure.Persistence;

public static class DatabaseRegistration
{
    private const string EntraScope = "https://ossrdbms-aad.database.windows.net/.default";

    /// <summary>
    /// Registers PostgreSQL. With Postgres:UseEntraAuth=true the connection string has no password:
    /// Npgsql asks the managed identity for a short-lived Entra token and refreshes it before expiry.
    /// </summary>
    public static IServiceCollection AddAppDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(sp =>
        {
            var connectionString = configuration.GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");

            var builder = new NpgsqlDataSourceBuilder(connectionString);

            if (configuration.GetValue<bool>("Postgres:UseEntraAuth"))
            {
                var credential = sp.GetRequiredService<TokenCredential>();
                builder.UsePeriodicPasswordProvider(
                    async (_, ct) =>
                    {
                        var token = await credential.GetTokenAsync(new TokenRequestContext([EntraScope]), ct);
                        return token.Token;
                    },
                    successRefreshInterval: TimeSpan.FromMinutes(45),
                    failureRefreshInterval: TimeSpan.FromSeconds(10));
            }

            return builder.Build();
        });

        services.AddDbContext<AppDbContext>((sp, options) =>
            options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));

        return services;
    }

    /// <summary>Applies migrations when they exist; for a fresh clone without migrations falls back to EnsureCreated.</summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.GetMigrations().Any())
        {
            await db.Database.MigrateAsync(cancellationToken);
        }
        else
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }
    }
}
