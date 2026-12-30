using CekideApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CekideApi.Infrastructure.Persistence.Configurations;

public sealed class MonthlyCheckoutAttemptConfiguration : IEntityTypeConfiguration<MonthlyCheckoutAttempt>
{
    public void Configure(EntityTypeBuilder<MonthlyCheckoutAttempt> builder)
    {
        builder.ToTable("monthly_checkout_attempts");
        builder.HasKey(attempt => attempt.Id);
        builder.Property(attempt => attempt.Period).HasMaxLength(7).IsFixedLength().IsUnicode(false);
        builder.Property(attempt => attempt.Amount).HasPrecision(18, 2);
        builder.Property(attempt => attempt.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(attempt => attempt.CheckoutUrl).HasMaxLength(2048);
        builder.Property(attempt => attempt.State).HasConversion<string>().HasMaxLength(20);
        builder.Property(attempt => attempt.RecoveryStatus).HasConversion<string>().HasMaxLength(10);
        builder.Property(attempt => attempt.BlockStatus).HasConversion<string>().HasMaxLength(15);
        builder.Property(attempt => attempt.AcknowledgementStatus).HasConversion<string>().HasMaxLength(10);
        builder.Property(attempt => attempt.AppliedProviderPaymentId).HasMaxLength(128);
        builder.Property(attempt => attempt.AcknowledgementConflict).HasMaxLength(2000);

        builder.HasOne<Student>().WithMany().HasForeignKey(attempt => attempt.StudentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(attempt => new { attempt.StudentId, attempt.Period })
            .IsUnique()
            .HasFilter(
                "[state] IN ('Creating', 'Open', 'Approved', 'CreationUnknown', 'Review')");
        builder.HasIndex(attempt => attempt.NextAttemptAt);
        builder.HasIndex(attempt => attempt.AuthcraftAttemptId).IsUnique();
    }
}

public sealed class PaymentIncidentConfiguration : IEntityTypeConfiguration<PaymentIncident>
{
    public void Configure(EntityTypeBuilder<PaymentIncident> builder)
    {
        builder.ToTable("payment_incidents");
        builder.HasKey(incident => incident.Id);
        builder.Property(incident => incident.Period).HasMaxLength(7).IsFixedLength().IsUnicode(false);
        builder.Property(incident => incident.Amount).HasPrecision(18, 2);
        builder.Property(incident => incident.RefundedAmount).HasPrecision(18, 2);
        builder.Property(incident => incident.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        builder.Property(incident => incident.ProviderPaymentId).HasMaxLength(128);
        builder.Property(incident => incident.IdentityKey).HasMaxLength(300);
        builder.Property(incident => incident.Reason).HasConversion<string>().HasMaxLength(30);
        builder.Property(incident => incident.Status).HasConversion<string>().HasMaxLength(10);
        builder.Property(incident => incident.ResolvedBy).HasMaxLength(100);
        builder.Property(incident => incident.ResolutionNote).HasMaxLength(PaymentIncident.MaxNoteLength);
        builder.HasOne<MonthlyCheckoutAttempt>().WithMany().HasForeignKey(incident => incident.AttemptId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Student>().WithMany().HasForeignKey(incident => incident.StudentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(incident => incident.IdentityKey)
            .IsUnique()
            .HasFilter("[status] = 'Open'");
        builder.HasIndex(incident => new { incident.Status, incident.CreatedAt, incident.Id });
    }
}

public sealed class PaymentIncidentVerificationConfiguration : IEntityTypeConfiguration<PaymentIncidentVerification>
{
    public void Configure(EntityTypeBuilder<PaymentIncidentVerification> builder)
    {
        builder.ToTable("payment_incident_verifications");
        builder.HasKey(verification => verification.Id);
        builder.Property(verification => verification.Actor).HasMaxLength(100);
        builder.Property(verification => verification.ProviderPaymentId).HasMaxLength(128);
        builder.Property(verification => verification.Note).HasMaxLength(PaymentIncident.MaxNoteLength);
        builder.Property(verification => verification.Outcome).HasMaxLength(30);
        builder.Property(verification => verification.Status).HasConversion<string>().HasMaxLength(10);
        builder.HasOne<PaymentIncident>().WithMany().HasForeignKey(verification => verification.IncidentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<MonthlyCheckoutAttempt>().WithMany().HasForeignKey(verification => verification.AttemptId).OnDelete(DeleteBehavior.Restrict);
    }
}
