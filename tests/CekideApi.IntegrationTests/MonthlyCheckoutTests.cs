using System.Net;
using System.Net.Http.Json;
using CekideApi.IntegrationTests.Infrastructure;

namespace CekideApi.IntegrationTests;

public class MonthlyCheckoutTests : ApiTestBase
{
    private const string StudentEmail = "student-1@example.com";

    [Fact]
    public async Task Checkout_requires_student_role_and_uses_camel_case()
    {
        var studentId = await CreateMonthlyStudentAsync();

        var ownerResponse = await Owner.PostAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout", null);
        var studentResponse = await Student.PostAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout", null);

        Assert.Equal(HttpStatusCode.Forbidden, ownerResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, studentResponse.StatusCode);
        var json = await ReadAsync(studentResponse);
        Assert.True(json.TryGetProperty("attemptId", out _));
        Assert.True(json.TryGetProperty("checkoutUrl", out _));
        Assert.True(json.TryGetProperty("blockStatus", out _));
        Assert.False(json.TryGetProperty("attempt_id", out _));

        var checkout = await Student.GetAsync($"/api/gym/me/payments/monthly/2026-11/checkout");
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        Assert.Equal(
            json.GetProperty("attemptId").GetGuid(),
            (await ReadAsync(checkout)).GetProperty("attemptId").GetGuid());
        Assert.True(studentId > 0);
    }

    [Fact]
    public async Task Checkout_rejects_future_paid_and_other_students_obligations()
    {
        var mine = await CreateMonthlyStudentAsync();
        await CreateMonthlyStudentAsync("other@example.com", "other");

        Assert.Equal(HttpStatusCode.BadRequest,
            (await Student.PostAsync("/api/gym/me/payments/monthly/2026-12/checkout", null)).StatusCode);

        await Teacher.PostAsJsonAsync($"/api/gym/students/{mine}/payments", new { period = "2026-11" });
        Assert.Equal(HttpStatusCode.Conflict,
            (await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Student.PostAsync("/api/gym/me/payments/monthly/2026-10/checkout", null)).StatusCode);
    }

    [Fact]
    public async Task Simultaneous_requests_reuse_one_checkout()
    {
        await CreateMonthlyStudentAsync();

        var requests = Enumerable.Range(0, 2)
            .Select(_ => Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null))
            .ToArray();
        var responses = await Task.WhenAll(requests);

        Assert.All(responses, response =>
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created));
        Assert.Equal(1, Factory.Payments.CreateCalls);
        Assert.Equal(
            1,
            await Factory.WithDbAsync(db => Task.FromResult(db.MonthlyCheckoutAttempts.Count())));
    }

    [Fact]
    public async Task Creation_unknown_returns_conflict_and_get_exposes_waiting_block()
    {
        await CreateMonthlyStudentAsync();
        Factory.Payments.ReturnCreationUnknown = true;

        var response = await Student.PostAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var state = await ReadAsync(await Student.GetAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout"));
        Assert.Equal("creation_unknown", state.GetProperty("state").GetString());
        Assert.Equal("waiting", state.GetProperty("blockStatus").GetString());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, state.GetProperty("blockedAt").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, state.GetProperty("checkoutUrl").ValueKind);
    }

    [Fact]
    public async Task Seller_account_unavailable_fails_without_false_success_or_checkout_url()
    {
        await CreateMonthlyStudentAsync();
        Factory.Payments.CreateUnavailable =
            new CekideApi.Application.Payments.CheckoutUnavailableException(
                "The tenant seller account is unavailable.")
            {
                StatusCode = 503
            };

        var response = await Student.PostAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout", null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("provider_unavailable", problem.GetProperty("code").GetString());
        var state = await ReadAsync(await Student.GetAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout"));
        Assert.Equal("creation_unknown", state.GetProperty("state").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null,
            state.GetProperty("checkoutUrl").ValueKind);
        Assert.Equal("waiting", state.GetProperty("blockStatus").GetString());
    }

    private async Task<int> CreateMonthlyStudentAsync(
        string email = StudentEmail, string planName = "Básico")
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync(planName);
        return (await CreateStudentAsync(email: email, planId: plan.GetProperty("id").GetInt32()))
            .GetProperty("id").GetInt32();
    }
}
