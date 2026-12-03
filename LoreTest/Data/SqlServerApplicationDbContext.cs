#nullable enable
using System;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

namespace LoreTest.Data
{
    /// <summary>
    /// SQL Server / Azure SQL specialization of ApplicationDbContext so EF Core maintains
    /// provider-specific SQL Server migrations separately from PostgreSQL migrations.
    /// </summary>
    public class SqlServerApplicationDbContext : ApplicationDbContext
    {
        public SqlServerApplicationDbContext(
            DbContextOptions<SqlServerApplicationDbContext> options,
            IServiceProvider serviceProvider)
            : base(options, serviceProvider)
        {
        }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Prevent SQL Server multiple cascade path errors across diamond FK graphs
            builder.Entity<CalendarEventAttendee>()
                .HasOne(a => a.User)
                .WithMany()
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<TestRun>()
                .HasOne(r => r.TestSuite)
                .WithMany()
                .HasForeignKey(r => r.TestSuiteId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<TestRun>()
                .HasOne(r => r.User)
                .WithMany()
                .HasForeignKey(r => r.StartedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<TestRunCaseResult>()
                .HasOne(r => r.TestCase)
                .WithMany()
                .HasForeignKey(r => r.TestCaseId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<TestRunStepResult>()
                .HasOne(r => r.TestStep)
                .WithMany()
                .HasForeignKey(r => r.TestStepId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class SqlServerDbContextFactory : IDesignTimeDbContextFactory<SqlServerApplicationDbContext>
    {
        public SqlServerApplicationDbContext CreateDbContext(string[] args)
        {
            var identityOptions = Options.Create(new IdentityOptions
            {
                Stores = { SchemaVersion = IdentitySchemaVersions.Version3 }
            });
            var designTimeServices = new DesignTimeServiceProvider(identityOptions);

            var optionsBuilder = new DbContextOptionsBuilder<SqlServerApplicationDbContext>();
            optionsBuilder
                .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=LoreTestDesign;Trusted_Connection=True;TrustServerCertificate=True;")
                .UseApplicationServiceProvider(designTimeServices);

            return new SqlServerApplicationDbContext(optionsBuilder.Options, designTimeServices);
        }

        private sealed class DesignTimeServiceProvider(IOptions<IdentityOptions> identityOptions) : IServiceProvider
        {
            public object? GetService(Type serviceType) =>
                serviceType == typeof(IOptions<IdentityOptions>) ? identityOptions : null;
        }
    }
}
