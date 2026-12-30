using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CekideApi.Application.Abstractions;
using CekideApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CekideApi.Infrastructure.Persistence;

/// <summary>EF Core context for the dedicated gym database (cekide-db).</summary>
public partial class CekideDbContext(DbContextOptions<CekideDbContext> options, IClock clock) : DbContext(options)
{
    public DbSet<Plan> Plans => Set<Plan>();

    public DbSet<PlanAttendanceLimits> PlanAttendanceLimits => Set<PlanAttendanceLimits>();

    public DbSet<AttendancePeriod> AttendancePeriods => Set<AttendancePeriod>();

    public DbSet<Attendance> Attendances => Set<Attendance>();

    public DbSet<KioskSession> KioskSessions => Set<KioskSession>();

    public DbSet<AttendanceQuotaNotification> AttendanceQuotaNotifications => Set<AttendanceQuotaNotification>();

    public DbSet<GymShift> GymShifts => Set<GymShift>();

    public DbSet<ShiftHabitualOccupancy> ShiftHabitualOccupancies => Set<ShiftHabitualOccupancy>();

    public DbSet<RecoveryWeek> RecoveryWeeks => Set<RecoveryWeek>();

    public DbSet<RecoveryCredit> RecoveryCredits => Set<RecoveryCredit>();

    public DbSet<RecoveryReservation> RecoveryReservations => Set<RecoveryReservation>();

    public DbSet<PassTariff> PassTariffs => Set<PassTariff>();

    public DbSet<Student> Students => Set<Student>();

    public DbSet<MonthlyPayment> MonthlyPayments => Set<MonthlyPayment>();

    public DbSet<ShortTermPass> ShortTermPasses => Set<ShortTermPass>();

    public DbSet<PaymentHistory> PaymentHistory => Set<PaymentHistory>();

    public DbSet<OverdueNotification> OverdueNotifications => Set<OverdueNotification>();

    public DbSet<StudentInvitation> StudentInvitations => Set<StudentInvitation>();

    public DbSet<MonthlyCheckoutAttempt> MonthlyCheckoutAttempts => Set<MonthlyCheckoutAttempt>();

    public DbSet<PaymentIncident> PaymentIncidents => Set<PaymentIncident>();

    public DbSet<PaymentIncidentVerification> PaymentIncidentVerifications => Set<PaymentIncidentVerification>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Timestamps are stored and read back as UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CekideDbContext).Assembly);

        if (Database.IsSqlServer())
        {
            modelBuilder.Entity<GymShift>().ToTable("gym_shifts", table =>
                table.HasCheckConstraint(
                    "CK_gym_shifts_duration",
                    "ends_at > starts_at"));
            modelBuilder.Entity<MonthlyCheckoutAttempt>().ToTable(
                "monthly_checkout_attempts",
                table =>
                {
                    table.HasCheckConstraint("CK_monthly_checkout_attempts_amount", "amount > 0");
                    table.HasCheckConstraint(
                        "CK_monthly_checkout_attempts_currency",
                        "LEN(currency) = 3 AND currency = UPPER(currency)");
                });
            modelBuilder.Entity<PaymentIncident>().ToTable(
                "payment_incidents",
                table =>
                {
                    table.HasCheckConstraint("CK_payment_incidents_amount", "amount > 0");
                    table.HasCheckConstraint(
                        "CK_payment_incidents_refund",
                        "refunded_amount IS NULL OR refunded_amount >= 0 AND refunded_amount <= amount");
                });
            modelBuilder.Entity<PaymentIncidentVerification>()
                .Property(verification => verification.Evidence)
                .HasColumnType("nvarchar(max)");
        }
        else if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            modelBuilder.Entity<GymShift>().ToTable("gym_shifts", table =>
                table.HasCheckConstraint(
                    "CK_gym_shifts_duration",
                    "ends_at > starts_at"));
            modelBuilder.Entity<MonthlyCheckoutAttempt>().ToTable(
                "monthly_checkout_attempts",
                table =>
                {
                    table.HasCheckConstraint("CK_monthly_checkout_attempts_amount", "amount > 0");
                    table.HasCheckConstraint(
                        "CK_monthly_checkout_attempts_currency",
                        "length(currency) = 3 AND currency = upper(currency)");
                });
            modelBuilder.Entity<PaymentIncident>().ToTable(
                "payment_incidents",
                table =>
                {
                    table.HasCheckConstraint("CK_payment_incidents_amount", "amount > 0");
                    table.HasCheckConstraint(
                        "CK_payment_incidents_refund",
                        "refunded_amount IS NULL OR CAST(refunded_amount AS REAL) >= 0 AND CAST(refunded_amount AS REAL) <= CAST(amount AS REAL)");
                });
            modelBuilder.Entity<PaymentIncidentVerification>()
                .Property(verification => verification.Evidence)
                .HasColumnType("TEXT");
        }

        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            // SQLite has no native rowversion; integration tests emulate it with a concurrency token.
            modelBuilder.Entity<KioskSession>()
                .Property(session => session.RowVersion)
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        }

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTimestamps();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTimestamps();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampTimestamps()
    {
        var now = clock.UtcNow.UtcDateTime;
        foreach (var entry in ChangeTracker.Entries<Entity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
                entry.Entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Property(e => e.CreatedAt).IsModified = false;
                entry.Entity.UpdatedAt = now;
            }

        }

        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            foreach (var kioskEntry in ChangeTracker.Entries<KioskSession>()
                         .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
            {
                var rowVersion = kioskEntry.Property(session => session.RowVersion);
                rowVersion.CurrentValue = RandomNumberGenerator.GetBytes(8);
                if (kioskEntry.State == EntityState.Modified)
                {
                    rowVersion.IsModified = true;
                }
            }
        }
    }

    public static string ToSnakeCase(string name) => SnakeBoundary().Replace(name, "$1_$2").ToLowerInvariant();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex SnakeBoundary();

    private sealed class UtcDateTimeConverter()
        : ValueConverter<DateTime, DateTime>(v => DateTime.SpecifyKind(v, DateTimeKind.Utc), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcDateTimeConverter()
        : ValueConverter<DateTime?, DateTime?>(
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v,
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
