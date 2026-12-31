using CekideApi.Application.Payments;
using CekideApi.Domain;

namespace CekideApi.IntegrationTests.Infrastructure;

public sealed class FakeAuthcraftPaymentClient : IAuthcraftPaymentClient
{
    public static readonly AuthcraftAttemptResult Incomplete = new(
        Guid.NewGuid(), Guid.Empty, "open", null, MonthlyCheckoutRecoveryStatus.Incomplete, null, []);

    public AuthcraftAttemptResult? RecoveryResult { get; set; }
    public int CreateCalls { get; private set; }
    public bool FailNextAcknowledgement { get; set; }
    public bool ReturnCreationUnknown { get; set; }
    public CheckoutUnavailableException? CreateUnavailable { get; set; }
    private readonly Dictionary<Guid, Guid> _attempts = [];

    public Task<AuthcraftCheckoutResult> CreateCheckoutAsync(
        Guid consumerReference, decimal amount, string currency, CancellationToken cancellationToken = default)
    {
        CreateCalls++;
        if (CreateUnavailable is not null)
        {
            throw CreateUnavailable;
        }
        var externalId = Guid.NewGuid();
        _attempts[externalId] = consumerReference;
        return Task.FromResult(ReturnCreationUnknown
            ? new AuthcraftCheckoutResult(externalId, "creation_unknown", null)
            : new AuthcraftCheckoutResult(
                externalId, "open", $"https://checkout.test/{externalId:D}", true));
    }

    public Task<AuthcraftAttemptResult> GetAttemptAsync(
        Guid attemptId, CancellationToken cancellationToken = default)
    {
        var consumerReference = _attempts[attemptId];
        var result = RecoveryResult is null
            ? new AuthcraftAttemptResult(
                attemptId,
                consumerReference,
                "approved",
                null,
                MonthlyCheckoutRecoveryStatus.Complete,
                DateTime.UtcNow,
                [new AuthcraftPaymentResult(
                    $"payment-{attemptId:N}", "approved", "accredited", 15000m, 0m, "ARS", DateTime.UtcNow)])
            : RecoveryResult with
            {
                AttemptId = attemptId,
                ConsumerReference = consumerReference
            };
        return Task.FromResult(result);
    }

    public async Task<AuthcraftVerificationResult> VerifyAsync(
        Guid attemptId, string? providerPaymentId, Guid? externalReference,
        CancellationToken cancellationToken = default) =>
        new(Guid.NewGuid(), "approved", DateTime.UtcNow, await GetAttemptAsync(attemptId, cancellationToken));

    public Task<AuthcraftAcknowledgementResult> AcknowledgeAsync(
        Guid attemptId, Guid consumerReference, string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        if (FailNextAcknowledgement)
        {
            FailNextAcknowledgement = false;
            throw new UpstreamServiceException("Simulated acknowledgement failure.");
        }

        return Task.FromResult(new AuthcraftAcknowledgementResult(
            attemptId, providerPaymentId, DateTime.UtcNow));
    }
}
