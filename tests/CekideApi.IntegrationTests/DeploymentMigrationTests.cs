using CekideApi.Infrastructure.Persistence;
using CekideApi.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace CekideApi.IntegrationTests;

public sealed class DeploymentMigrationTests : IAsyncLifetime
{
    private readonly string _databaseName = $"cekide_attendance_test_deployment_{Guid.NewGuid():N}";
    private readonly CekideDbContext _context;
    private bool _ownsDatabase;

    public DeploymentMigrationTests()
    {
        var connection = new SqlConnectionStringBuilder(AttendanceSqlServerFixture.ValidateConnectionString(
            Environment.GetEnvironmentVariable(AttendanceSqlServerFixture.ConnectionVariable)))
        {
            InitialCatalog = _databaseName
        };
        _context = new CekideDbContext(
            new DbContextOptionsBuilder<CekideDbContext>().UseSqlServer(connection.ConnectionString).Options,
            new FakeClock());
    }

    public async Task InitializeAsync()
    {
        var creator = _context.GetService<IRelationalDatabaseCreator>();
        if (await creator.ExistsAsync())
        {
            throw new InvalidOperationException("The uniquely named deployment test database already exists.");
        }

        _ownsDatabase = true;
        await creator.CreateAsync();
    }

    [Fact]
    public async Task Migrations_fail_closed_and_are_idempotent_without_losing_test_data()
    {
        var migrator = _context.GetService<IMigrator>();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => migrator.MigrateAsync("missing-deployment-test-migration"));
        Assert.Contains("missing-deployment-test-migration", failure.Message, StringComparison.Ordinal);
        Assert.Empty(await _context.Database.GetAppliedMigrationsAsync());

        await _context.Database.MigrateAsync();
        var appliedMigrations = await _context.Database.GetAppliedMigrationsAsync();
        Assert.NotEmpty(appliedMigrations);

        var createdAt = new DateTime(2026, 11, 7, 12, 0, 0, DateTimeKind.Utc);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO plans (name, monthly_price, is_active, created_at, updated_at)
            VALUES ({"deployment-migration-test"}, {1000m}, {true}, {createdAt}, {createdAt});
            """);

        await _context.Database.MigrateAsync();

        Assert.Equal(appliedMigrations, await _context.Database.GetAppliedMigrationsAsync());
        var plan = await _context.Plans.SingleAsync(plan => plan.Name == "deployment-migration-test");
        Assert.Equal(1000m, plan.MonthlyPrice);
    }

    public async Task DisposeAsync()
    {
        if (_ownsDatabase)
        {
            await _context.Database.EnsureDeletedAsync();
        }

        await _context.DisposeAsync();
    }
}
