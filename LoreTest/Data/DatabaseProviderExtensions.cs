#nullable enable
using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LoreTest.Data
{
    public enum DatabaseProvider
    {
        PostgreSql = 0,
        SqlServer = 1
    }

    public static class DatabaseProviderExtensions
    {
        public static DatabaseProvider ResolveDatabaseProvider(IConfiguration configuration)
        {
            var raw = configuration["Database:Provider"]?.Trim();
            if (string.IsNullOrWhiteSpace(raw) ||
                raw.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return DatabaseProvider.PostgreSql;
            }

            if (raw.Equals("SqlServer", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("AzureSql", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("MsSql", StringComparison.OrdinalIgnoreCase))
            {
                return DatabaseProvider.SqlServer;
            }

            throw new InvalidOperationException(
                $"Unsupported Database:Provider '{raw}'. Supported values are 'PostgreSql' and 'SqlServer'.");
        }

        public static IServiceCollection AddLoreTestDatabase(
            this IServiceCollection services,
            IConfiguration configuration)
        {
            var connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

            var provider = ResolveDatabaseProvider(configuration);

            if (provider == DatabaseProvider.SqlServer)
            {
                services.AddDbContextFactory<SqlServerApplicationDbContext>(options =>
                    options.UseSqlServer(connectionString, sql =>
                        sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)));

                services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(sp =>
                    new SqlServerDbContextFactoryAdapter(
                        sp.GetRequiredService<IDbContextFactory<SqlServerApplicationDbContext>>()));

                services.AddScoped<ApplicationDbContext>(sp =>
                    sp.GetRequiredService<IDbContextFactory<SqlServerApplicationDbContext>>().CreateDbContext());
            }
            else
            {
                services.AddDbContextFactory<ApplicationDbContext>(options =>
                    options.UseNpgsql(connectionString));

                services.AddScoped<ApplicationDbContext>(sp =>
                    sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());
            }

            return services;
        }

        private sealed class SqlServerDbContextFactoryAdapter(
            IDbContextFactory<SqlServerApplicationDbContext> inner) : IDbContextFactory<ApplicationDbContext>
        {
            public ApplicationDbContext CreateDbContext() => inner.CreateDbContext();
        }
    }
}
