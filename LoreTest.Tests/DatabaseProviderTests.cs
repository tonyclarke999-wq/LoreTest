using System;
using System.Collections.Generic;
using LoreTest.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LoreTest.Tests
{
    [TestClass]
    public class DatabaseProviderTests
    {
        [TestMethod]
        public void ResolveDatabaseProvider_DefaultsToPostgreSql()
        {
            var config = new ConfigurationBuilder().Build();
            Assert.AreEqual(DatabaseProvider.PostgreSql, DatabaseProviderExtensions.ResolveDatabaseProvider(config));
        }

        [TestMethod]
        public void ResolveDatabaseProvider_SupportsSqlServerAndAzureSqlAliases()
        {
            var cfg1 = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = "SqlServer" })
                .Build();
            var cfg2 = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = "AzureSql" })
                .Build();

            Assert.AreEqual(DatabaseProvider.SqlServer, DatabaseProviderExtensions.ResolveDatabaseProvider(cfg1));
            Assert.AreEqual(DatabaseProvider.SqlServer, DatabaseProviderExtensions.ResolveDatabaseProvider(cfg2));
        }

        [TestMethod]
        public void ResolveDatabaseProvider_InvalidProvider_Throws()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = "Oracle" })
                .Build();

            bool threw = false;
            try
            {
                DatabaseProviderExtensions.ResolveDatabaseProvider(config);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Assert.IsTrue(threw, "Expected unsupported Database:Provider to throw InvalidOperationException.");
        }

        [TestMethod]
        public void AddLoreTestDatabase_SqlServer_ResolvesSqlServerApplicationDbContext()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "SqlServer",
                    ["ConnectionStrings:DefaultConnection"] = "Server=(localdb)\\mssqllocaldb;Database=LoreTestUnitTest;Trusted_Connection=True;"
                })
                .Build();

            var services = new ServiceCollection();
            services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Stores.SchemaVersion = Microsoft.AspNetCore.Identity.IdentitySchemaVersions.Version3;
            }).AddEntityFrameworkStores<ApplicationDbContext>();
            services.AddLoreTestDatabase(config);
            using var provider = services.BuildServiceProvider();

            var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            using var db = factory.CreateDbContext();

            Assert.IsInstanceOfType(db, typeof(SqlServerApplicationDbContext));
            Assert.IsTrue(db.Database.IsSqlServer());
        }

        [TestMethod]
        public void AddLoreTestDatabase_PostgreSql_ResolvesNpgsqlApplicationDbContext()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "PostgreSql",
                    ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Port=5432;Database=loretest;Username=postgres;Password=test"
                })
                .Build();

            var services = new ServiceCollection();
            services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Stores.SchemaVersion = Microsoft.AspNetCore.Identity.IdentitySchemaVersions.Version3;
            }).AddEntityFrameworkStores<ApplicationDbContext>();
            services.AddLoreTestDatabase(config);
            using var provider = services.BuildServiceProvider();

            var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            using var db = factory.CreateDbContext();

            Assert.AreEqual(typeof(ApplicationDbContext), db.GetType());
            Assert.IsTrue(db.Database.IsNpgsql());
        }

        [TestMethod]
        public void SqlServerApplicationDbContext_HasNoPendingModelChanges()
        {
            var services = new ServiceCollection();
            services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Stores.SchemaVersion = Microsoft.AspNetCore.Identity.IdentitySchemaVersions.Version3;
            }).AddEntityFrameworkStores<ApplicationDbContext>();

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "SqlServer",
                    ["ConnectionStrings:DefaultConnection"] = "Server=(localdb)\\mssqllocaldb;Database=LoreTestPendingCheck;Trusted_Connection=True;"
                })
                .Build();
            services.AddLoreTestDatabase(config);

            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            if (db.Database.HasPendingModelChanges())
            {
                var differ = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsModelDiffer>(db);
                var migrationsAssembly = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>(db);
                var runtimeInitializer = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IModelRuntimeInitializer>(db);
                var designTimeModel = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(db).Model;
                var snapshotModel = migrationsAssembly.ModelSnapshot?.Model;
                if (snapshotModel != null)
                {
                    snapshotModel = runtimeInitializer.Initialize(snapshotModel);
                }
                var diffs = differ.GetDifferences(snapshotModel?.GetRelationalModel(), designTimeModel.GetRelationalModel());
                Assert.Fail($"Pending model changes ({diffs.Count}): " + string.Join("; ", diffs.Select(d => d.GetType().Name + ":" + d.ToString())));
            }
        }
    }
}
