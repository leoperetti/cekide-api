using CekideApi.Application.Abstractions;
using CekideApi.Application.Students;
using CekideApi.Domain;

namespace CekideApi.Application.Payments;

public sealed class MonthlyCheckoutService(
    StudentLinkingService linking,
    IStudentRepository students,
    IPlanRepository plans,
    IPaymentRepository payments,
    IMonthlyCheckoutAttemptRepository attempts,
    IAuthcraftPaymentClient client,
    IUnitOfWork unitOfWork,
    IClock clock,
    MonthlyCheckoutSettings settings)
{
    public async Task<MonthlyCheckoutStartResult> StartAsync(
        string? identityId,
        string? email,
        string? accessToken,
        string rawPeriod,
        CancellationToken cancellationToken = default)
    {
        if (!settings.Enabled)
        {
            throw new AttendanceException(503, "monthly_checkout_disabled", "Monthly checkout is disabled.");
        }

        var link = await linking.TryLinkAsync(identityId, email, accessToken, cancellationToken);
        var student = link.Outcome switch
        {
            LinkOutcome.Linked or LinkOutcome.AlreadyLinked => link.Student!,
            LinkOutcome.Inactive => throw new ForbiddenException("The student is inactive."),
            _ => throw new NotFoundException("This account is not linked to a student.")
        };
        if (!student.IsActive)
        {
            throw new ForbiddenException("The student is inactive.");
        }

        var period = PaymentPeriod.Parse(rawPeriod);
        var today = GymCalendar.Today(clock.UtcNow);
        if (period > PaymentPeriod.From(today))
        {
            throw new DomainValidationException("Future monthly payments cannot be checked out.");
        }

        if (PaymentRules.ObligationFor(student, period) is null)
        {
            throw new NotFoundException($"No monthly obligation exists for {period}.");
        }

        if (await payments.PaidMonthlyExistsAsync(student.Id, period.ToString(), cancellationToken))
        {
            throw new AttendanceException(409, "monthly_payment_paid", "The monthly payment is already paid.");
        }

        var planId = student.PlanIdOn(period.FirstDay)
                     ?? throw new NotFoundException($"No monthly obligation exists for {period}.");
        var plan = await plans.GetByIdAsync(planId, cancellationToken)
                   ?? throw new DomainValidationException("The student's plan was not found.");

        var current = await attempts.GetForStudentPeriodAsync(student.Id, period.ToString(), cancellationToken);
        if (current is not null)
        {
            return ExistingResult(current);
        }

        var now = clock.UtcNow.UtcDateTime;
        var attempt = MonthlyCheckoutAttempt.Create(
            student.Id, period, plan.MonthlyPrice, settings.Currency, now);
        attempts.Add(attempt);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConflictException)
        {
            attempts.Discard(attempt);
            var winner = await attempts.GetForStudentPeriodAsync(
                student.Id, period.ToString(), cancellationToken);
            if (winner is null)
            {
                throw;
            }

            return ExistingResult(winner);
        }

        try
        {
            var checkout = await client.CreateCheckoutAsync(
                attempt.Id, attempt.Amount, attempt.Currency, cancellationToken);
            if (checkout.State.Equals("creation_unknown", StringComparison.OrdinalIgnoreCase))
            {
                attempt.MarkCreationUnknown(now, checkout.AttemptId);
            }
            else if (!string.IsNullOrWhiteSpace(checkout.CheckoutUrl))
            {
                attempt.MarkOpen(checkout.AttemptId, checkout.CheckoutUrl, clock.UtcNow.UtcDateTime);
            }
            else if (checkout.State.Equals("creating", StringComparison.OrdinalIgnoreCase))
            {
                attempt.AssociateAuthcraft(checkout.AttemptId, clock.UtcNow.UtcDateTime);
                attempt.UpdateProviderResult(
                    MonthlyCheckoutRecoveryStatus.Incomplete, null, false, clock.UtcNow.UtcDateTime);
            }
            else
            {
                throw new UpstreamServiceException("AuthCraft returned an invalid checkout state.");
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            if (attempt.State == MonthlyCheckoutState.CreationUnknown)
            {
                throw new AttendanceException(
                    409, "payment_review_required", "The payment creation result is unknown; review is required.");
            }

            var statusCreated = checkout.IsNew &&
                                attempt.State == MonthlyCheckoutState.Open;
            return new MonthlyCheckoutStartResult(
                statusCreated ? 201 : 200, MonthlyCheckoutResponse.From(attempt));
        }
        catch (CheckoutConflictException)
        {
            attempts.Remove(attempt);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw new ConflictException("The payment request conflicted with an existing AuthCraft attempt.");
        }
        catch (CheckoutSubmissionUnknownException)
        {
            attempt.MarkCreationUnknown(clock.UtcNow.UtcDateTime);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw new AttendanceException(
                409, "payment_review_required", "The payment creation result is unknown; review is required.");
        }
        catch (CheckoutUnavailableException exception)
        {
            attempt.MarkCreationUnknown(clock.UtcNow.UtcDateTime);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw new AttendanceException(
                503, "provider_unavailable", exception.Message);
        }
        catch (UpstreamServiceException)
        {
            attempts.Remove(attempt);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw;
        }
    }

    public async Task<MonthlyCheckoutResponse> GetAsync(
        string? identityId,
        string? email,
        string rawPeriod,
        CancellationToken cancellationToken = default)
    {
        var period = PaymentPeriod.Parse(rawPeriod);
        var student = await ResolveStudentAsync(identityId, email, cancellationToken);
        var attempt = await attempts.GetForStudentPeriodAsync(student.Id, period.ToString(), cancellationToken)
                      ?? throw new NotFoundException($"No checkout attempt exists for {period}.");
        return MonthlyCheckoutResponse.From(attempt);
    }

    private static MonthlyCheckoutStartResult ExistingResult(MonthlyCheckoutAttempt attempt)
    {
        if (attempt.BlockStatus != MonthlyCheckoutBlockStatus.None ||
            attempt.State is MonthlyCheckoutState.CreationUnknown or MonthlyCheckoutState.Review
                or MonthlyCheckoutState.Approved or MonthlyCheckoutState.Applied)
        {
            var code = attempt.State == MonthlyCheckoutState.Applied
                ? "monthly_payment_paid"
                : "payment_review_required";
            throw new AttendanceException(409, code, "The monthly payment cannot be checked out again.");
        }

        if (attempt.State == MonthlyCheckoutState.Creating)
        {
            return new MonthlyCheckoutStartResult(200, MonthlyCheckoutResponse.From(attempt));
        }

        if (attempt.State == MonthlyCheckoutState.Open &&
            string.IsNullOrWhiteSpace(attempt.CheckoutUrl))
        {
            throw new AttendanceException(
                409, "payment_review_required", "The existing checkout cannot be resumed safely.");
        }

        return new MonthlyCheckoutStartResult(200, MonthlyCheckoutResponse.From(attempt));
    }

    private async Task<Student> ResolveStudentAsync(
        string? identityId, string? email, CancellationToken cancellationToken)
    {
        var student = !string.IsNullOrWhiteSpace(identityId)
            ? await students.GetByIdentityIdAsync(identityId, cancellationToken)
            : null;
        if (student is null && !string.IsNullOrWhiteSpace(email))
        {
            var normalized = Student.NormalizeEmail(email);
            student = await students.GetByEmailAsync(normalized, cancellationToken);
            if (student is not null && student.IdentityId is not null &&
                !string.Equals(student.IdentityId, identityId, StringComparison.Ordinal))
            {
                student = null;
            }
        }

        return student is { IsActive: true }
            ? student
            : throw new NotFoundException("This account is not linked to an active student.");
    }
}

public sealed record MonthlyCheckoutStartResult(int StatusCode, MonthlyCheckoutResponse Response);

public sealed class MonthlyCheckoutSettings
{
    public bool Enabled { get; init; }
    public string Currency { get; init; } = "ARS";
    public string CursorSigningKey { get; init; } = string.Empty;
}
