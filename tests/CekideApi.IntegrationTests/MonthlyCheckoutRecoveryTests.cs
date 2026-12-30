using CekideApi.IntegrationTests.Infrastructure;

namespace CekideApi.IntegrationTests;

public class MonthlyCheckoutRecoveryTests : ApiTestBase
{
    [Fact]
    public async Task Incomplete_recovery_never_authorizes_another_checkout()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        await CreateStudentAsync(email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());

        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);
        Factory.Payments.RecoveryResult = FakeAuthcraftPaymentClient.Incomplete;

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();
        var repeated = await Student.PostAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout", null);

        Assert.NotEqual(System.Net.HttpStatusCode.Created, repeated.StatusCode);
        var state = await Factory.WithDbAsync(db =>
            Task.FromResult(db.MonthlyCheckoutAttempts.Single()));
        Assert.Equal("Incomplete", state.RecoveryStatus.ToString());
        Assert.Equal(0, await Factory.WithDbAsync(db => Task.FromResult(db.MonthlyPayments.Count())));
    }
}
