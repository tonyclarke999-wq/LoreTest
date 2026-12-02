#nullable enable
using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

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
            var optionsBuilder = new DbContextOptionsBuilder<SqlServerApplicationDbContext>();
            optionsBuilder.UseSqlServer(
                "Server=(localdb)\\mssqllocaldb;Database=LoreTestDesign;Trusted_Connection=True;TrustServerCertificate=True;");

            return new SqlServerApplicationDbContext(optionsBuilder.Options, new EmptyServiceProvider());
        }

        private sealed class EmptyServiceProvider : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
