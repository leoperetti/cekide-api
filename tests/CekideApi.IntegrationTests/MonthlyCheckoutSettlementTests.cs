using System.Net;
using System.Net.Http.Json;
using CekideApi.Application.Payments;
using CekideApi.Domain;
using CekideApi.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CekideApi.IntegrationTests;

public class MonthlyCheckoutSettlementTests : ApiTestBase
{
    [Fact]
    public async Task Approved_checkout_is_applied_once_and_acknowledgement_is_durable()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        var student = await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        var first = await Student.PostAsync(
            "/api/gym/me/payments/monthly/2026-11/checkout", null);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();
        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        var payments = await Student.GetAsync("/api/gym/me/payments");
        var json = await ReadAsync(payments);
        Assert.Equal("paid", json[0].GetProperty("status").GetString());
        var databaseState = await Factory.WithDbAsync(db => Task.FromResult(new
        {
            Payments = db.MonthlyPayments.Count(),
            History = db.PaymentHistory.Count(),
            Attempts = db.MonthlyCheckoutAttempts.Count()
        }));
        Assert.Equal(1, databaseState.Payments);
        Assert.Equal(1, databaseState.Attempts);
        Assert.Equal(1, databaseState.History);
        var attempt = await Factory.WithDbAsync(db =>
            Task.FromResult(db.MonthlyCheckoutAttempts.Single()));
        Assert.Equal(MonthlyCheckoutRecoveryStatus.Complete, attempt.RecoveryStatus);
        Assert.NotNull(attempt.LastVerifiedAt);
        Assert.Equal(MonthlyCheckoutAckStatus.Delivered, attempt.AcknowledgementStatus);
    }

    [Fact]
    public async Task Failed_acknowledgement_retries_without_duplicating_payment()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);
        Factory.Payments.FailNextAcknowledgement = true;

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();
        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();
        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(61));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        var state = await Factory.WithDbAsync(db =>
            Task.FromResult(new
            {
                Payments = db.MonthlyPayments.Count(),
                History = db.PaymentHistory.Count(),
                Acknowledgement = db.MonthlyCheckoutAttempts.Single().AcknowledgementStatus
            }));
        Assert.Equal(1, state.Payments);
        Assert.Equal(1, state.History);
        Assert.Equal(MonthlyCheckoutAckStatus.Delivered, state.Acknowledgement);
    }

    [Fact]
    public async Task Provider_payment_cannot_be_voided_locally()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        var payment = await Factory.WithDbAsync(db =>
            Task.FromResult(db.MonthlyPayments.Single()));
        var response = await Owner.DeleteAsync($"/api/gym/payments/{payment.Id}?kind=monthly");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var stored = await Factory.WithDbAsync(db =>
            Task.FromResult(db.MonthlyPayments.Single()));
        Assert.Equal(PaymentStatus.Paid, stored.Status);
        Assert.Equal(MonthlyCheckoutState.Applied,
            await Factory.WithDbAsync(db =>
                Task.FromResult(db.MonthlyCheckoutAttempts.Single().State)));
    }

    [Fact]
    public async Task Refunded_approval_is_not_applied_and_creates_one_deduplicated_incident()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);
        Factory.Payments.RecoveryResult = new AuthcraftAttemptResult(
            Guid.NewGuid(), Guid.Empty, "approved", null,
            MonthlyCheckoutRecoveryStatus.Complete, DateTime.UtcNow,
            [new AuthcraftPaymentResult("refund-1", "approved", "accredited", 15000m, 500m, "ARS", DateTime.UtcNow)]);

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();
        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        Assert.Empty(await Factory.WithDbAsync(db => Task.FromResult(db.MonthlyPayments.ToList())));
        var incidents = await Factory.WithDbAsync(db =>
            Task.FromResult(db.PaymentIncidents.AsNoTracking().ToList()));
        Assert.Single(incidents);
        Assert.Equal(PaymentIncidentReason.RefundOrChargeback, incidents[0].Reason);
    }

    [Fact]
    public async Task Fully_refunded_provider_status_opens_refund_incident()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        var student = await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);
        Factory.Payments.RecoveryResult = new AuthcraftAttemptResult(
            Guid.NewGuid(), Guid.Empty, "refunded", null,
            MonthlyCheckoutRecoveryStatus.Complete, DateTime.UtcNow,
            [new AuthcraftPaymentResult("refund-1", "refunded", "refunded", 15000m, 15000m, "ARS", DateTime.UtcNow)]);

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        Assert.Single(await Factory.WithDbAsync(db => Task.FromResult(db.PaymentIncidents.ToList())));
        var incident = await Factory.WithDbAsync(db => Task.FromResult(db.PaymentIncidents.Single()));
        Assert.Equal(PaymentIncidentReason.RefundOrChargeback, incident.Reason);
        Assert.Equal(15000m, incident.RefundedAmount);
    }

    [Fact]
    public async Task Manual_payment_wins_and_external_charge_becomes_an_incident()
    {
        Factory.Clock.SetBuenosAiresDate(2026, 11, 1);
        var plan = await CreatePlanAsync();
        var student = await CreateStudentAsync(
            email: "student-1@example.com", planId: plan.GetProperty("id").GetInt32());
        await Student.PostAsync("/api/gym/me/payments/monthly/2026-11/checkout", null);
        await Teacher.PostAsJsonAsync(
            $"/api/gym/students/{student.GetProperty("id").GetInt32()}/payments",
            new { period = "2026-11" });

        Factory.Clock.Set(Factory.Clock.UtcNow.AddSeconds(31));
        await Factory.RunMonthlyCheckoutRecoveryAsync();

        Assert.Single(await Factory.WithDbAsync(db => Task.FromResult(db.MonthlyPayments.ToList())));
        Assert.Contains(
            await Factory.WithDbAsync(db => Task.FromResult(db.PaymentIncidents.ToList())),
            incident => incident.Reason == PaymentIncidentReason.DuplicateCharge);
    }
}
