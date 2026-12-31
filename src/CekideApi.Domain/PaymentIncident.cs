namespace CekideApi.Domain;

public enum PaymentIncidentReason
{
    DuplicateCharge,
    AmountMismatch,
    CurrencyMismatch,
    ApplicationFailed,
    CreationUnknown,
    RefundOrChargeback,
    Other
}

public enum PaymentIncidentStatus
{
    Open,
    Resolved
}

public sealed class PaymentIncident
{
    public const int MaxNoteLength = 1000;

    private PaymentIncident()
    {
    }

    public Guid Id { get; private set; }
    public Guid AttemptId { get; private set; }
    public int StudentId { get; private set; }
    public string Period { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public string? ProviderPaymentId { get; private set; }
    public string IdentityKey { get; private set; } = string.Empty;
    public PaymentIncidentReason Reason { get; private set; }
    public PaymentIncidentStatus Status { get; private set; }
    public decimal? RefundedAmount { get; private set; }
    public string? Evidence { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public string? ResolvedBy { get; private set; }
    public string? ResolutionNote { get; private set; }

    public static PaymentIncident Create(
        MonthlyCheckoutAttempt attempt,
        PaymentIncidentReason reason,
        string? providerPaymentId,
        decimal? refundedAmount,
        string? evidence,
        DateTime nowUtc)
    {
        if (refundedAmount is < 0 || refundedAmount > attempt.Amount)
        {
            throw new DomainValidationException("Refunded amount is outside the valid range.");
        }

        var providerPaymentIdValue = NormalizeOptional(providerPaymentId);
        var incident = new PaymentIncident
        {
            Id = Guid.NewGuid(),
            AttemptId = attempt.Id,
            StudentId = attempt.StudentId,
            Period = attempt.Period,
            Amount = attempt.Amount,
            Currency = attempt.Currency,
            ProviderPaymentId = providerPaymentIdValue,
            Reason = reason,
            Status = PaymentIncidentStatus.Open,
            RefundedAmount = refundedAmount,
            Evidence = NormalizeOptional(evidence),
            CreatedAt = nowUtc
        };
        incident.IdentityKey = $"{attempt.Id:N}|{(int)reason}|{providerPaymentIdValue ?? "none"}";
        return incident;
    }

    public void Resolve(string actor, string note, DateTime nowUtc)
    {
        if (Status == PaymentIncidentStatus.Resolved)
        {
            throw new ConflictException("The incident is already resolved.");
        }

        ResolvedAt = nowUtc;
        ResolvedBy = NormalizeRequired(actor, "Resolution actor");
        ResolutionNote = NormalizeNote(note);
        Status = PaymentIncidentStatus.Resolved;
    }

    public static string NormalizeNote(string? note)
    {
        var normalized = note?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            throw new DomainValidationException("Resolution note is required.");
        }

        if (normalized.Length > MaxNoteLength)
        {
            throw new DomainValidationException($"Resolution note cannot exceed {MaxNoteLength} characters.");
        }

        return normalized;
    }

    private static string NormalizeRequired(string? value, string field)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            throw new DomainValidationException($"{field} is required.");
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public enum PaymentVerificationOutcome
{
    Accepted,
    Rejected
}

public sealed class PaymentIncidentVerification
{
    private PaymentIncidentVerification()
    {
    }

    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }
    public Guid AttemptId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public string? ProviderPaymentId { get; private set; }
    public Guid? ExternalReference { get; private set; }
    public string Note { get; private set; } = string.Empty;
    public string Outcome { get; private set; } = string.Empty;
    public string Evidence { get; private set; } = string.Empty;
    public PaymentVerificationOutcome Status { get; private set; }
    public DateTime VerifiedAt { get; private set; }

    public static PaymentIncidentVerification Record(
        PaymentIncident incident,
        string actor,
        string? providerPaymentId,
        Guid? externalReference,
        string note,
        string outcome,
        string evidence,
        PaymentVerificationOutcome status,
        DateTime nowUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            AttemptId = incident.AttemptId,
            Actor = actor.Trim(),
            ProviderPaymentId = string.IsNullOrWhiteSpace(providerPaymentId) ? null : providerPaymentId.Trim(),
            ExternalReference = externalReference,
            Note = PaymentIncident.NormalizeNote(note),
            Outcome = outcome,
            Evidence = evidence,
            Status = status,
            VerifiedAt = nowUtc
        };
}
