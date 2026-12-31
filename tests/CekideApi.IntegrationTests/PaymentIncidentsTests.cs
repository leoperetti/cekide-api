using System.Net;
using System.Net.Http.Json;
using CekideApi.Application.Payments;
using CekideApi.Domain;
using CekideApi.IntegrationTests.Infrastructure;

namespace CekideApi.IntegrationTests;

public class PaymentIncidentsTests : ApiTestBase
{
    [Fact]
    public async Task Incident_endpoints_are_owner_only_and_validate_page_size()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Teacher.GetAsync("/api/gym/payment-incidents")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Owner.GetAsync("/api/gym/payment-incidents?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await Owner.GetAsync("/api/gym/payment-incidents?pageSize=1")).StatusCode);
    }

    [Fact]
    public async Task Owner_can_verify_and_resolve_an_incident_without_unblocking_checkout()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);
        Factory.Payments.RecoveryResult = new AuthcraftAttemptResult(
            Guid.NewGuid(), Guid.Empty, "approved", null,
            MonthlyCheckoutRecoveryStatus.Complete, DateTime.UtcNow,
            [new AuthcraftPaymentResult(
                "refund-verify", "approved", "accredited", 15000m, 15000m, "ARS", DateTime.UtcNow)]);
        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        var list = await ReadAsync(await Owner.GetAsync("/api/gym/payment-incidents?pageSize=1"));
        var incident = list.GetProperty("items")[0];
        var incidentId = incident.GetProperty("id").GetGuid();
        var externalReference = incident.GetProperty("externalReference").GetGuid();
        Assert.True(incident.TryGetProperty("attemptId", out _));
        Assert.Equal("manual_review", incident.GetProperty("blockStatus").GetString());

        Factory.Payments.RecoveryResult = new AuthcraftAttemptResult(
            externalReference, Guid.NewGuid(), "approved", null,
            MonthlyCheckoutRecoveryStatus.Complete, DateTime.UtcNow,
            [new AuthcraftPaymentResult(
                "refund-verify", "approved", "accredited", 15000m, 0m, "ARS", DateTime.UtcNow)]);
        var verification = await Owner.PostAsJsonAsync(
            $"/api/gym/payment-incidents/{incidentId}/verify",
            new
            {
                providerPaymentId = "refund-verify",
                externalReference,
                note = "Panel provider evidence reviewed."
            });
        Assert.Equal(HttpStatusCode.OK, verification.StatusCode);
        Assert.Equal("approved", (await ReadAsync(verification)).GetProperty("outcome").GetString());

        var resolve = await Owner.PostAsJsonAsync(
            $"/api/gym/payment-incidents/{incidentId}/resolve",
            new { note = "External refund reconciled." });
        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        var resolved = await ReadAsync(resolve);
        Assert.Equal("resolved", resolved.GetProperty("status").GetString());
        Assert.Equal("owner-1", resolved.GetProperty("resolvedBy").GetString());
        Assert.NotEqual(
            HttpStatusCode.Created,
            (await Student.PostAsync(
                "/api/gym/me/payments/monthly/2026-11/checkout", null)).StatusCode);
    }
}
