using System.Text.Json;
using CekideApi.Application.Abstractions;
using CekideApi.Domain;

namespace CekideApi.Application.Payments;

public sealed class MonthlyCheckoutSettlementService(
    IMonthlyCheckoutAttemptRepository attempts,
    IPaymentRepository payments,
    IPaymentIncidentRepository incidents,
    IUnitOfWork unitOfWork,
    IClock clock)
{
    public async Task ProcessAsync(
        MonthlyCheckoutAttempt attempt,
        AuthcraftAttemptResult result,
        CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow.UtcDateTime;
        var lastVerifiedAt = result.LastVerifiedAt?.UtcDateTime;
        var approved = result.Payments
            .Where(payment => payment.Status.Equals("approved", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var refunded = result.Payments.Where(payment => payment.RefundedAmount is > 0m).ToList();
        var unknownRefund = approved.Where(payment => payment.RefundedAmount is null).ToList();
        var invalidRefund = approved.Where(payment =>
            payment.RefundedAmount is < 0m || payment.RefundedAmount > payment.Amount).ToList();

        if (refunded.Count > 0)
        {
            foreach (var payment in refunded)
            {
                await OpenIncidentAsync(
                    attempt, PaymentIncidentReason.RefundOrChargeback, payment.ProviderPaymentId,
                    payment.RefundedAmount,
                    "Approved payment has a verified partial or total refund.", cancellationToken);
            }

            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, true, now);
            attempt.ReviewDifferences(now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        if (unknownRefund.Count > 0 || invalidRefund.Count > 0)
        {
            await ReviewUnknownAsync(attempt, approved.FirstOrDefault(), cancellationToken);
            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, approved.Count > 0, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        if (result.RecoveryStatus != MonthlyCheckoutRecoveryStatus.Complete)
        {
            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, approved.Count > 0, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        if (approved.Count > 1)
        {
            foreach (var payment in approved)
            {
                await OpenIncidentAsync(
                    attempt, PaymentIncidentReason.DuplicateCharge, payment.ProviderPaymentId,
                    payment.RefundedAmount, "Multiple approved provider payments were recovered.", cancellationToken);
            }

            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, true, now);
            attempt.ReviewDifferences(now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        if (approved.Count == 0)
        {
            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, false, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        var providerPayment = approved[0];
        if (providerPayment.Amount != attempt.Amount)
        {
            await OpenIncidentAsync(
                attempt, PaymentIncidentReason.AmountMismatch, providerPayment.ProviderPaymentId,
                providerPayment.RefundedAmount,
                $"Expected {attempt.Amount:0.00}; provider returned {providerPayment.Amount:0.00}.",
                cancellationToken);
            attempt.ReviewDifferences(now);
            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, true, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        if (!string.Equals(providerPayment.Currency, attempt.Currency, StringComparison.OrdinalIgnoreCase))
        {
            await OpenIncidentAsync(
                attempt, PaymentIncidentReason.CurrencyMismatch, providerPayment.ProviderPaymentId,
                providerPayment.RefundedAmount,
                $"Expected {attempt.Currency}; provider returned {providerPayment.Currency}.",
                cancellationToken);
            attempt.ReviewDifferences(now);
            attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, true, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        attempt.UpdateProviderResult(result.RecoveryStatus, lastVerifiedAt, true, now);
        try
        {
            if (await ApplyAsync(attempt, providerPayment.ProviderPaymentId, now, cancellationToken))
            {
                return;
            }
        }
        catch (ConflictException)
        {
            unitOfWork.ClearTrackedChanges();
            attempt = await attempts.GetAsync(attempt.Id, cancellationToken)
                      ?? throw new InvalidOperationException("The checkout attempt disappeared during settlement.");
        }

        await OpenIncidentAsync(
            attempt, PaymentIncidentReason.DuplicateCharge, providerPayment.ProviderPaymentId,
            providerPayment.RefundedAmount,
            "A matching local monthly payment already exists.", cancellationToken);
        attempt.ReviewDifferences(now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> ApplyAsync(
        MonthlyCheckoutAttempt attempt,
        string providerPaymentId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (attempt.State == MonthlyCheckoutState.Applied)
        {
            return true;
        }

        if (await payments.PaidMonthlyExistsAsync(attempt.StudentId, attempt.Period, cancellationToken))
        {
            return false;
        }

        var period = PaymentPeriod.Parse(attempt.Period);
        var payment = MonthlyPayment.Create(
            attempt.StudentId,
            period,
            attempt.Amount,
            GymCalendar.Today(clock.UtcNow),
            "system",
            now);
        var snapshot = JsonSerializer.Serialize(new
        {
            student_id = payment.StudentId,
            period = payment.Period,
            amount = payment.Amount,
            paid_on = payment.PaidOn,
            status = "paid",
            provider_payment_id = providerPaymentId,
            checkout_attempt_id = attempt.Id
        });
        var creationUnknown = await incidents.ListOpenForAttemptAsync(attempt.Id, cancellationToken);

        await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            payments.AddMonthly(payment);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            payments.AddHistory(PaymentHistory.Record(
                PaymentKind.Monthly, payment.Id, PaymentAction.Created, null, snapshot, "system", now));
            attempt.MarkApplied(providerPaymentId, now);
            foreach (var incident in creationUnknown.Where(incident =>
                         incident.Reason == PaymentIncidentReason.CreationUnknown))
            {
                incident.Resolve("system", "A valid provider payment was recovered and applied.", now);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }, cancellationToken);
        return true;
    }

    private async Task ReviewUnknownAsync(
        MonthlyCheckoutAttempt attempt,
        AuthcraftPaymentResult? payment,
        CancellationToken cancellationToken)
    {
        await OpenIncidentAsync(
            attempt,
            PaymentIncidentReason.Other,
            payment?.ProviderPaymentId,
            payment?.RefundedAmount,
            "The provider did not verify a valid zero refunded amount.",
            cancellationToken);
        attempt.ReviewDifferences(clock.UtcNow.UtcDateTime);
    }

    private async Task OpenIncidentAsync(
        MonthlyCheckoutAttempt attempt,
        PaymentIncidentReason reason,
        string? providerPaymentId,
        decimal? refundedAmount,
        string evidence,
        CancellationToken cancellationToken)
    {
        if (await incidents.GetOpenAsync(attempt.Id, reason, providerPaymentId, cancellationToken) is not null)
        {
            return;
        }

        incidents.Add(PaymentIncident.Create(
            attempt,
            reason,
            providerPaymentId,
            refundedAmount is >= 0m && refundedAmount <= attempt.Amount ? refundedAmount : null,
            evidence,
            clock.UtcNow.UtcDateTime));
    }
}
