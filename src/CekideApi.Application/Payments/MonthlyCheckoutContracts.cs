using System.Text.Json.Serialization;
using CekideApi.Domain;

namespace CekideApi.Application.Payments;

public sealed record MonthlyCheckoutResponse(
    [property: JsonPropertyName("attemptId")] Guid AttemptId,
    [property: JsonPropertyName("externalReference")] Guid? ExternalReference,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("checkoutUrl")] string? CheckoutUrl,
    [property: JsonPropertyName("blockStatus")] string BlockStatus,
    [property: JsonPropertyName("blockedAt")] DateTime? BlockedAt)
{
    public static MonthlyCheckoutResponse From(MonthlyCheckoutAttempt attempt) =>
        new(
            attempt.Id,
            attempt.AuthcraftAttemptId,
            ToContract(attempt.State),
            attempt.BlockStatus == MonthlyCheckoutBlockStatus.None ? attempt.CheckoutUrl : null,
            ToContract(attempt.BlockStatus),
            attempt.BlockedAt);

    private static string ToContract(MonthlyCheckoutState state) => state switch
    {
        MonthlyCheckoutState.CreationUnknown => "creation_unknown",
        _ => state.ToString().ToLowerInvariant()
    };

    private static string ToContract(MonthlyCheckoutBlockStatus status) => status switch
    {
        MonthlyCheckoutBlockStatus.ManualReview => "manual_review",
        _ => status.ToString().ToLowerInvariant()
    };
}

public sealed record AuthcraftCheckoutResult(
    Guid AttemptId,
    string State,
    string? CheckoutUrl,
    bool IsNew = false);

public sealed record AuthcraftPaymentResult(
    string ProviderPaymentId,
    string Status,
    string? StatusDetail,
    decimal Amount,
    decimal? RefundedAmount,
    string Currency,
    DateTimeOffset UpdatedAt);

public sealed record AuthcraftAttemptResult(
    Guid AttemptId,
    Guid ConsumerReference,
    string State,
    string? CheckoutUrl,
    MonthlyCheckoutRecoveryStatus RecoveryStatus,
    DateTimeOffset? LastVerifiedAt,
    IReadOnlyList<AuthcraftPaymentResult> Payments);

public sealed record AuthcraftVerificationResult(
    Guid VerificationId,
    string Outcome,
    DateTimeOffset VerifiedAt,
    AuthcraftAttemptResult Attempt);

public sealed record AuthcraftAcknowledgementResult(
    Guid AttemptId,
    string ProviderPaymentId,
    DateTimeOffset AcknowledgedAt);

public interface IAuthcraftPaymentClient
{
    Task<AuthcraftCheckoutResult> CreateCheckoutAsync(
        Guid consumerReference, decimal amount, string currency, CancellationToken cancellationToken = default);

    Task<AuthcraftAttemptResult> GetAttemptAsync(Guid attemptId, CancellationToken cancellationToken = default);

    Task<AuthcraftVerificationResult> VerifyAsync(
        Guid attemptId, string? providerPaymentId, Guid? externalReference,
        CancellationToken cancellationToken = default);

    Task<AuthcraftAcknowledgementResult> AcknowledgeAsync(
        Guid attemptId, Guid consumerReference, string providerPaymentId,
        CancellationToken cancellationToken = default);
}

public sealed class CheckoutSubmissionUnknownException(string message) : Exception(message);

public sealed class CheckoutConflictException(string message) : Exception(message);

public sealed class CheckoutUnavailableException(string message) : Exception(message)
{
    public string? RetryAfter { get; init; }
    public int StatusCode { get; init; } = 503;
}
