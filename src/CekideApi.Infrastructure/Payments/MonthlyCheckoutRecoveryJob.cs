using CekideApi.Application.Abstractions;
using CekideApi.Application.Payments;
using CekideApi.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CekideApi.Infrastructure.Payments;

public sealed class MonthlyCheckoutRecoveryJob(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    MonthlyPaymentOptions options,
    ILogger<MonthlyCheckoutRecoveryJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Monthly payment recovery is disabled.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessOnceAsync(stoppingToken);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Monthly checkout recovery cycle failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }
    }

    public async Task ProcessOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!options.Enabled)
        {
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var attempts = scope.ServiceProvider.GetRequiredService<IMonthlyCheckoutAttemptRepository>();
        var incidents = scope.ServiceProvider.GetRequiredService<PaymentIncidentService>();
        var client = scope.ServiceProvider.GetRequiredService<IAuthcraftPaymentClient>();
        var settlement = scope.ServiceProvider.GetRequiredService<MonthlyCheckoutSettlementService>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var now = clock.UtcNow.UtcDateTime;
        var due = await attempts.ListDueAsync(now, cancellationToken: cancellationToken);

        foreach (var attempt in due)
        {
            try
            {
                if (attempt.AcknowledgementStatus is MonthlyCheckoutAckStatus.Pending or MonthlyCheckoutAckStatus.Conflict)
                {
                    await DeliverAcknowledgementAsync(
                        attempt, client, unitOfWork, cancellationToken);
                    continue;
                }

                attempt.EscalateUncertainty(now);
                if (attempt.State == MonthlyCheckoutState.CreationUnknown &&
                    attempt.BlockStatus == MonthlyCheckoutBlockStatus.ManualReview)
                {
                    await incidents.OpenAsync(
                        attempt,
                        PaymentIncidentReason.CreationUnknown,
                        null,
                        "Checkout creation remained uncertain for at least fifteen minutes.",
                        cancellationToken);
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                }

                if (attempt.CreatedAt <= now.AddDays(-335))
                {
                    await incidents.OpenAsync(
                        attempt,
                        PaymentIncidentReason.Other,
                        null,
                        "The attempt will leave the provider's recoverable twelve-month horizon within thirty days.",
                        cancellationToken);
                    if (attempt.CreatedAt <= now.AddDays(-365) &&
                        attempt.State != MonthlyCheckoutState.Applied)
                    {
                        attempt.ReviewDifferences(now);
                    }
                }

                if (attempt.FailureStartedAt is { } failureStarted &&
                    now >= failureStarted.AddMinutes(15))
                {
                    await incidents.OpenAsync(
                        attempt,
                        PaymentIncidentReason.Other,
                        attempt.AppliedProviderPaymentId,
                        "Provider recovery has remained incomplete for at least fifteen minutes.",
                        cancellationToken);
                }

                if (attempt.AuthcraftAttemptId is not { } authcraftAttemptId)
                {
                    if (attempt.State == MonthlyCheckoutState.CreationUnknown)
                    {
                        var recovered = await client.CreateCheckoutAsync(
                            attempt.Id, attempt.Amount, attempt.Currency, cancellationToken);
                        if (!string.IsNullOrWhiteSpace(recovered.CheckoutUrl))
                        {
                            attempt.MarkOpen(
                                recovered.AttemptId, recovered.CheckoutUrl, clock.UtcNow.UtcDateTime);
                        }
                        else
                        {
                            attempt.MarkCreationUnknown(
                                clock.UtcNow.UtcDateTime, recovered.AttemptId);
                        }
                    }

                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    continue;
                }

                var result = await client.GetAttemptAsync(authcraftAttemptId, cancellationToken);
                await settlement.ProcessAsync(attempt, result, cancellationToken);
            }
            catch (CheckoutSubmissionUnknownException exception)
            {
                logger.LogWarning(exception, "Monthly checkout acknowledgement is uncertain for {AttemptId}.", attempt.Id);
                if (attempt.AcknowledgementStatus is MonthlyCheckoutAckStatus.Pending)
                {
                    attempt.RecordAcknowledgementFailure(null, clock.UtcNow.UtcDateTime);
                }
                else
                {
                    attempt.RecordFailure(null, clock.UtcNow.UtcDateTime);
                }
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (CheckoutUnavailableException exception)
            {
                logger.LogWarning(exception, "AuthCraft rate-limited or delayed recovery for {AttemptId}.", attempt.Id);
                if (attempt.AcknowledgementStatus is MonthlyCheckoutAckStatus.Pending)
                {
                    attempt.RecordAcknowledgementFailure(
                        exception.RetryAfter, clock.UtcNow.UtcDateTime);
                }
                else
                {
                    attempt.RecordFailure(exception.RetryAfter, clock.UtcNow.UtcDateTime);
                }
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (UpstreamServiceException exception)
            {
                logger.LogWarning(exception, "Monthly checkout recovery failed for {AttemptId}.", attempt.Id);
                if (attempt.AcknowledgementStatus is MonthlyCheckoutAckStatus.Pending)
                {
                    attempt.RecordAcknowledgementFailure(null, clock.UtcNow.UtcDateTime);
                }
                else
                {
                    attempt.RecordFailure(null, clock.UtcNow.UtcDateTime);
                }
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (CheckoutConflictException exception)
            {
                attempt.MarkAcknowledgementConflict(exception.Message, clock.UtcNow.UtcDateTime);
                await incidents.OpenAsync(
                    attempt,
                    PaymentIncidentReason.ApplicationFailed,
                    attempt.AppliedProviderPaymentId,
                    exception.Message,
                    cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }
    }

    private async Task DeliverAcknowledgementAsync(
        MonthlyCheckoutAttempt attempt,
        IAuthcraftPaymentClient client,
        IUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        if (attempt.AuthcraftAttemptId is not { } externalId ||
            string.IsNullOrWhiteSpace(attempt.AppliedProviderPaymentId))
        {
            attempt.MarkAcknowledgementConflict(
                "The applied attempt is missing AuthCraft acknowledgement references.",
                clock.UtcNow.UtcDateTime);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return;
        }

        var acknowledgement = await client.AcknowledgeAsync(
            externalId, attempt.Id, attempt.AppliedProviderPaymentId, cancellationToken);
        if (acknowledgement.AttemptId != externalId ||
            acknowledgement.ProviderPaymentId != attempt.AppliedProviderPaymentId)
        {
            throw new CheckoutConflictException("AuthCraft returned acknowledgement data for another payment.");
        }

        attempt.MarkAcknowledged(clock.UtcNow.UtcDateTime);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
