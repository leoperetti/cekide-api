using System.Net;
using System.Net.Http.Json;
using CekideApi.Application.Payments;
using CekideApi.Infrastructure.Invitations;
using CekideApi.Infrastructure.Payments;
using System.Text.Json;
using CekideApi.Domain;

namespace CekideApi.UnitTests;

public class AuthcraftPaymentClientTests
{
    [Fact]
    public async Task Sends_service_key_and_reads_camel_case_contract()
    {
        var attemptId = Guid.NewGuid();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = JsonContent.Create(new
            {
                attemptId,
                state = "open",
                checkoutUrl = "https://checkout.example/payment"
            })
        });
        using var http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        var client = new AuthcraftPaymentClient(
            http,
            new AuthcraftOptions { BaseUrl = "https://authcraft.example" },
            new MonthlyPaymentOptions
            {
                ServiceToken = "test-secret",
                TimeoutSeconds = 5
            });

        var result = await client.CreateCheckoutAsync(Guid.NewGuid(), 15000m, "ARS");

        Assert.Equal(attemptId, result.AttemptId);
        Assert.True(result.IsNew);
        Assert.Equal("test-secret", handler.Request!.Headers.GetValues("X-Payment-Service-Key").Single());
        Assert.DoesNotContain(handler.Request.Headers, header => header.Key == "Authorization");
        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal(
            new[] { "amount", "consumerReference", "currency" },
            body.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.False(body.RootElement.TryGetProperty("tenantId", out _));
        Assert.False(body.RootElement.TryGetProperty("accountId", out _));
        Assert.False(body.RootElement.TryGetProperty("returnUrl", out _));
    }

    [Fact]
    public async Task Service_unavailable_preserves_retry_after_for_durable_recovery()
    {
        var handler = new RecordingHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                TimeSpan.FromSeconds(90));
            return response;
        });
        using var http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        var client = new AuthcraftPaymentClient(
            http,
            new AuthcraftOptions { BaseUrl = "https://authcraft.example" },
            new MonthlyPaymentOptions { ServiceToken = "test-secret", TimeoutSeconds = 5 });

        var exception = await Assert.ThrowsAsync<CheckoutUnavailableException>(() =>
            client.GetAttemptAsync(Guid.NewGuid()));

        Assert.Equal("90", exception.RetryAfter);
        Assert.Equal(503, exception.StatusCode);
    }

    [Fact]
    public async Task Rate_limit_preserves_retry_after_and_429_for_the_api_consumer()
    {
        var handler = new RecordingHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                TimeSpan.FromSeconds(37));
            return response;
        });
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var client = new AuthcraftPaymentClient(
            http,
            new AuthcraftOptions { BaseUrl = "https://authcraft.example" },
            new MonthlyPaymentOptions { ServiceToken = "test-secret", TimeoutSeconds = 5 });

        var exception = await Assert.ThrowsAsync<CheckoutUnavailableException>(() =>
            client.GetAttemptAsync(Guid.NewGuid()));

        Assert.Equal("37", exception.RetryAfter);
        Assert.Equal(429, exception.StatusCode);
    }

    [Fact]
    public async Task Rejected_tenant_service_identity_is_an_upstream_failure_not_a_checkout()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var client = new AuthcraftPaymentClient(
            http,
            new AuthcraftOptions { BaseUrl = "https://authcraft.example" },
            new MonthlyPaymentOptions { ServiceToken = "wrong-tenant-secret", TimeoutSeconds = 5 });

        var exception = await Assert.ThrowsAsync<UpstreamServiceException>(() =>
            client.CreateCheckoutAsync(Guid.NewGuid(), 100, "ARS"));

        Assert.Contains("service identity", exception.Message);
        Assert.Equal("wrong-tenant-secret",
            handler.Request!.Headers.GetValues("X-Payment-Service-Key").Single());
        Assert.DoesNotContain(handler.Request.Headers, header =>
            header.Key.Equals("X-Tenant-Id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Seller_account_or_secret_store_unavailability_is_not_a_success_response()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = JsonContent.Create(new
                {
                    title = "Seller account unavailable",
                    detail = "The tenant does not have an active seller account."
                })
            });
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var client = new AuthcraftPaymentClient(
            http,
            new AuthcraftOptions { BaseUrl = "https://authcraft.example" },
            new MonthlyPaymentOptions { ServiceToken = "test-secret", TimeoutSeconds = 5 });

        var exception = await Assert.ThrowsAsync<CheckoutUnavailableException>(() =>
            client.CreateCheckoutAsync(Guid.NewGuid(), 100, "ARS"));

        Assert.Equal(503, exception.StatusCode);
        Assert.DoesNotContain("checkoutUrl", handler.RequestBody ?? string.Empty);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> response) :
        HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return response(request);
        }
    }
}
