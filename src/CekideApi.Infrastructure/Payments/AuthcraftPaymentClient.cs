using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CekideApi.Application.Payments;
using CekideApi.Domain;
using CekideApi.Infrastructure.Invitations;

namespace CekideApi.Infrastructure.Payments;

public sealed class AuthcraftPaymentClient(
    HttpClient http,
    AuthcraftOptions authcraft,
    MonthlyPaymentOptions options) : IAuthcraftPaymentClient
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    public async Task<AuthcraftCheckoutResult> CreateCheckoutAsync(
        Guid consumerReference, decimal amount, string currency, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "api/payments/attempts",
            new { consumerReference, amount, currency },
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Created || response.IsSuccessStatusCode)
        {
            var result = await ReadRequiredAsync<AuthcraftCheckoutResult>(response, cancellationToken);
            return result with { IsNew = response.StatusCode == HttpStatusCode.Created };
        }

        throw await MapAsync(response, cancellationToken);
    }

    public async Task<AuthcraftAttemptResult> GetAttemptAsync(
        Guid attemptId, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Get, $"api/payments/attempts/{attemptId:D}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await MapAsync(response, cancellationToken);
        }

        return await ReadRequiredAsync<AuthcraftAttemptResult>(response, cancellationToken);
    }

    public async Task<AuthcraftVerificationResult> VerifyAsync(
        Guid attemptId, string? providerPaymentId, Guid? externalReference,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            $"api/payments/attempts/{attemptId:D}/verify",
            new { providerPaymentId, externalReference },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await MapAsync(response, cancellationToken);
        }

        var envelope = await ReadRequiredAsync<VerificationEnvelope>(response, cancellationToken);
        return new AuthcraftVerificationResult(
            envelope.VerificationId,
            envelope.Outcome,
            envelope.VerifiedAt,
            new AuthcraftAttemptResult(
                attemptId,
                Guid.Empty,
                envelope.State,
                envelope.CheckoutUrl,
                ParseRecovery(envelope.RecoveryStatus),
                envelope.LastVerifiedAt,
                envelope.Payments));
    }

    public async Task<AuthcraftAcknowledgementResult> AcknowledgeAsync(
        Guid attemptId, Guid consumerReference, string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            $"api/payments/attempts/{attemptId:D}/acknowledge",
            new { consumerReference, providerPaymentId },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await MapAsync(response, cancellationToken);
        }

        return await ReadRequiredAsync<AuthcraftAcknowledgementResult>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceToken))
        {
            throw new UpstreamServiceException("Monthly payment service identity is not configured.");
        }

        if (string.IsNullOrWhiteSpace(authcraft.BaseUrl) ||
            !Uri.TryCreate(authcraft.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
        {
            throw new UpstreamServiceException("authcraft-api is not configured (Authcraft:BaseUrl).");
        }

        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        request.Headers.Add("X-Payment-Service-Key", options.ServiceToken);
        request.Content = body is null ? null : JsonContent.Create(body, options: JsonOptions);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds)));
        try
        {
            return await http.SendAsync(request, timeout.Token);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or TaskCanceledException &&
            !cancellationToken.IsCancellationRequested)
        {
            throw method == HttpMethod.Post
                ? new CheckoutSubmissionUnknownException("The AuthCraft payment request result is unknown.")
                : new UpstreamServiceException("AuthCraft could not be reached.");
        }
    }

    private static async Task<T> ReadRequiredAsync<T>(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using (response)
        {
            try
            {
                return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
                       ?? throw new UpstreamServiceException("AuthCraft returned an empty response.");
            }
            catch (JsonException)
            {
                throw new UpstreamServiceException("AuthCraft returned an unreadable response.");
            }
        }
    }

    private static Task<Exception> MapAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var statusCode = response.StatusCode;
        var retryAfter = response.Headers.RetryAfter?.ToString();
        response.Dispose();
        return Task.FromResult<Exception>(statusCode switch
        {
            HttpStatusCode.Conflict => new CheckoutConflictException("The payment reference conflicts in AuthCraft."),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new UpstreamServiceException("AuthCraft rejected the service identity."),
            HttpStatusCode.ServiceUnavailable => new CheckoutUnavailableException(
                "AuthCraft could not complete the checkout request.")
            {
                RetryAfter = retryAfter
            },
            HttpStatusCode.TooManyRequests =>
                new CheckoutUnavailableException("AuthCraft rate-limited the request.")
                {
                    RetryAfter = retryAfter,
                    StatusCode = 429
                },
            _ => new UpstreamServiceException($"AuthCraft returned {(int)statusCode}.")
        });
    }

    private static MonthlyCheckoutRecoveryStatus ParseRecovery(string? value) =>
        value?.ToLowerInvariant() switch
        {
            "complete" => MonthlyCheckoutRecoveryStatus.Complete,
            "failed" => MonthlyCheckoutRecoveryStatus.Failed,
            _ => MonthlyCheckoutRecoveryStatus.Incomplete
        };

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    private sealed record VerificationEnvelope(
        [property: JsonPropertyName("verificationId")] Guid VerificationId,
        [property: JsonPropertyName("outcome")] string Outcome,
        [property: JsonPropertyName("verifiedAt")] DateTimeOffset VerifiedAt,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("checkoutUrl")] string? CheckoutUrl,
        [property: JsonPropertyName("recoveryStatus")] string RecoveryStatus,
        [property: JsonPropertyName("lastVerifiedAt")] DateTimeOffset? LastVerifiedAt,
        [property: JsonPropertyName("payments")] IReadOnlyList<AuthcraftPaymentResult> Payments);
}
