namespace CekideApi.Domain;

public enum MonthlyCheckoutState
{
    Creating,
    Open,
    Approved,
    Rejected,
    Cancelled,
    CreationUnknown,
    Review,
    Applied
}

public enum MonthlyCheckoutBlockStatus
{
    None,
    Waiting,
    ManualReview
}

public enum MonthlyCheckoutAckStatus
{
    Pending,
    Delivered,
    Conflict
}

public enum MonthlyCheckoutRecoveryStatus
{
    Incomplete,
    Complete,
    Failed
}

public sealed class MonthlyCheckoutAttempt
{
    private MonthlyCheckoutAttempt()
    {
    }

    public Guid Id { get; private set; }
    public int StudentId { get; private set; }
    public string Period { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public Guid? AuthcraftAttemptId { get; private set; }
    public string? CheckoutUrl { get; private set; }
    public MonthlyCheckoutState State { get; private set; }
    public MonthlyCheckoutRecoveryStatus RecoveryStatus { get; private set; }
    public DateTime? LastVerifiedAt { get; private set; }
    public MonthlyCheckoutBlockStatus BlockStatus { get; private set; }
    public DateTime? BlockedAt { get; private set; }
    public string? AppliedProviderPaymentId { get; private set; }
    public MonthlyCheckoutAckStatus? AcknowledgementStatus { get; private set; }
    public DateTime? NextAttemptAt { get; private set; }
    public DateTime? FailureStartedAt { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public DateTime? AcknowledgedAt { get; private set; }
    public string? AcknowledgementConflict { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public static MonthlyCheckoutAttempt Create(
        int studentId, PaymentPeriod period, decimal amount, string currency, DateTime nowUtc)
    {
        var normalizedCurrency = NormalizeCurrency(currency);
        return new MonthlyCheckoutAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            Period = period.ToString(),
            Amount = Money.EnsureValid(amount, "Amount"),
            Currency = normalizedCurrency,
            State = MonthlyCheckoutState.Creating,
            RecoveryStatus = MonthlyCheckoutRecoveryStatus.Incomplete,
            BlockStatus = MonthlyCheckoutBlockStatus.None,
            NextAttemptAt = nowUtc,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };
    }

    public void MarkOpen(Guid authcraftAttemptId, string checkoutUrl, DateTime nowUtc)
    {
        AuthcraftAttemptId = authcraftAttemptId;
        CheckoutUrl = ValidateUrl(checkoutUrl);
        State = MonthlyCheckoutState.Open;
        FailureStartedAt = null;
        ConsecutiveFailures = 0;
        NextAttemptAt = nowUtc.AddSeconds(30);
        UpdatedAt = nowUtc;
    }

    public void MarkCreationUnknown(DateTime nowUtc, Guid? authcraftAttemptId = null)
    {
        AuthcraftAttemptId = authcraftAttemptId ?? AuthcraftAttemptId;
        State = MonthlyCheckoutState.CreationUnknown;
        BeginBlock(nowUtc);
        UpdatedAt = nowUtc;
    }

    public void AssociateAuthcraft(Guid authcraftAttemptId, DateTime nowUtc)
    {
        AuthcraftAttemptId = authcraftAttemptId;
        UpdatedAt = nowUtc;
    }

    public void UpdateProviderResult(
        MonthlyCheckoutRecoveryStatus recoveryStatus,
        DateTime? lastVerifiedAt,
        bool hasApprovedPayment,
        DateTime nowUtc)
    {
        RecoveryStatus = recoveryStatus;
        if (hasApprovedPayment && State != MonthlyCheckoutState.Applied)
        {
            State = MonthlyCheckoutState.Approved;
        }

        if (recoveryStatus == MonthlyCheckoutRecoveryStatus.Complete)
        {
            LastVerifiedAt = lastVerifiedAt ?? nowUtc;
            FailureStartedAt = null;
            ConsecutiveFailures = 0;
        }

        ScheduleNext(nowUtc);
        UpdatedAt = nowUtc;
    }

    public void RecordFailure(string? retryAfter, DateTime nowUtc)
    {
        FailureStartedAt ??= nowUtc;
        ConsecutiveFailures++;
        RecoveryStatus = MonthlyCheckoutRecoveryStatus.Failed;
        var delays = new[] { 30, 60, 120, 240, 480, 900 };
        var delay = delays[Math.Min(ConsecutiveFailures - 1, delays.Length - 1)];
        if (int.TryParse(retryAfter, out var providerDelay))
        {
            delay = Math.Max(delay, providerDelay);
        }

        NextAttemptAt = nowUtc.AddSeconds(delay);
        UpdatedAt = nowUtc;
    }

    public void RecordAcknowledgementFailure(string? retryAfter, DateTime nowUtc)
    {
        ConsecutiveFailures++;
        var delays = new[] { 30, 60, 120, 240, 480, 900 };
        var delay = delays[Math.Min(ConsecutiveFailures - 1, delays.Length - 1)];
        if (int.TryParse(retryAfter, out var providerDelay))
        {
            delay = Math.Max(delay, providerDelay);
        }

        AcknowledgementStatus = MonthlyCheckoutAckStatus.Pending;
        NextAttemptAt = nowUtc.AddSeconds(delay);
        UpdatedAt = nowUtc;
    }

    public void ReviewDifferences(DateTime nowUtc)
    {
        if (State == MonthlyCheckoutState.Applied)
        {
            return;
        }

        State = MonthlyCheckoutState.Review;
        BlockStatus = MonthlyCheckoutBlockStatus.ManualReview;
        BlockedAt ??= nowUtc;
        CheckoutUrl = null;
        UpdatedAt = nowUtc;
    }

    public void EscalateUncertainty(DateTime nowUtc)
    {
        if (State != MonthlyCheckoutState.CreationUnknown || BlockStatus == MonthlyCheckoutBlockStatus.ManualReview)
        {
            return;
        }

        if (BlockedAt is { } started && nowUtc >= started.AddMinutes(15))
        {
            BlockStatus = MonthlyCheckoutBlockStatus.ManualReview;
            UpdatedAt = nowUtc;
        }
    }

    public void MarkApplied(string providerPaymentId, DateTime nowUtc)
    {
        AppliedProviderPaymentId = providerPaymentId;
        AcknowledgementStatus = MonthlyCheckoutAckStatus.Pending;
        AcknowledgedAt = null;
        AcknowledgementConflict = null;
        State = MonthlyCheckoutState.Applied;
        BlockStatus = MonthlyCheckoutBlockStatus.None;
        BlockedAt = null;
        CheckoutUrl = null;
        NextAttemptAt = nowUtc.AddSeconds(30);
        UpdatedAt = nowUtc;
    }

    public void MarkAcknowledged(DateTime nowUtc)
    {
        AcknowledgementStatus = MonthlyCheckoutAckStatus.Delivered;
        AcknowledgedAt = nowUtc;
        AcknowledgementConflict = null;
        NextAttemptAt = nowUtc.AddHours(24);
        UpdatedAt = nowUtc;
    }

    public void MarkAcknowledgementConflict(string evidence, DateTime nowUtc)
    {
        AcknowledgementStatus = MonthlyCheckoutAckStatus.Conflict;
        AcknowledgementConflict = string.IsNullOrWhiteSpace(evidence) ? "AuthCraft reported an acknowledgement conflict." : evidence.Trim();
        UpdatedAt = nowUtc;
    }

    public void RetryAcknowledgementAfter(DateTime nextAttemptUtc)
    {
        AcknowledgementStatus = MonthlyCheckoutAckStatus.Pending;
        NextAttemptAt = nextAttemptUtc;
    }

    private void BeginBlock(DateTime nowUtc)
    {
        BlockStatus = MonthlyCheckoutBlockStatus.Waiting;
        BlockedAt ??= nowUtc;
        CheckoutUrl = null;
        NextAttemptAt = nowUtc.AddSeconds(30);
    }

    private void ScheduleNext(DateTime nowUtc)
    {
        var age = nowUtc - CreatedAt;
        NextAttemptAt = State == MonthlyCheckoutState.Applied
            ? nowUtc.AddHours(24)
            : nowUtc.Add(age <= TimeSpan.FromMinutes(15) ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5));
    }

    public static string NormalizeCurrency(string? currency)
    {
        var normalized = currency?.Trim().ToUpperInvariant();
        if (normalized is not { Length: 3 } || normalized.Any(character => character is < 'A' or > 'Z'))
        {
            throw new DomainValidationException("Currency must be a three-letter ISO code.");
        }

        return normalized;
    }

    private static string ValidateUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("https" or "http"))
        {
            throw new DomainValidationException("Checkout URL is invalid.");
        }

        return parsed.ToString();
    }
}
