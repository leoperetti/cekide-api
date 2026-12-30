using CekideApi.Infrastructure.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CekideApi.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef`; requires an explicit CekideDatabaseConnectionString environment variable.</summary>
public sealed class CekideDbContextFactory : IDesignTimeDbContextFactory<CekideDbContext>
{
    public CekideDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(DependencyInjection.ConnectionStringKey);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {DependencyInjection.ConnectionStringKey} explicitly before creating an EF design-time context.");
        }

        var options = new DbContextOptionsBuilder<CekideDbContext>().UseSqlServer(connectionString).Options;
        return new CekideDbContext(options, new SystemClock());
    }
}
