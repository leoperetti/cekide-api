using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CekideApi.Application.Abstractions;
using CekideApi.Domain;

namespace CekideApi.Application.Payments;

public sealed class PaymentIncidentService(
    IPaymentIncidentRepository incidents,
    IPaymentIncidentVerificationRepository verifications,
    IMonthlyCheckoutAttemptRepository attempts,
    IAuthcraftPaymentClient client,
    MonthlyCheckoutSettlementService settlement,
    IUnitOfWork unitOfWork,
    IClock clock,
    MonthlyCheckoutSettings settings)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<PaymentIncidentListResponse> ListAsync(
        string? status, string? cursor, int pageSize, CancellationToken cancellationToken = default)
    {
        if (pageSize is < 1 or > 100)
        {
            throw new DomainValidationException("pageSize must be an integer from 1 to 100.");
        }

        PaymentIncidentStatus? parsedStatus = status?.Trim().ToLowerInvariant() switch
        {
            null or "" or "open" => PaymentIncidentStatus.Open,
            "resolved" => PaymentIncidentStatus.Resolved,
            "all" => null,
            _ => throw new DomainValidationException("status must be one of: open, resolved, all.")
        };
        var cursorData = DecodeCursor(cursor, status, pageSize);
        var rows = await incidents.ListAsync(
            parsedStatus, cursorData?.CreatedAt, cursorData?.Id, pageSize + 1, cancellationToken);
        var items = new List<PaymentIncidentDto>();
        foreach (var row in rows.Take(pageSize))
        {
            var attempt = await attempts.GetAsync(row.AttemptId, cancellationToken)
                          ?? throw new NotFoundException("The payment attempt for an incident was not found.");
            items.Add(PaymentIncidentDto.From(row, attempt));
        }

        var next = rows.Count > pageSize
            ? EncodeCursor(rows[pageSize - 1].CreatedAt, rows[pageSize - 1].Id, status, pageSize)
            : null;
        return new PaymentIncidentListResponse(items, next);
    }

    public async Task<PaymentIncidentDto> ResolveAsync(
        Guid id, string actor, string note, CancellationToken cancellationToken = default)
    {
        var incident = await incidents.GetAsync(id, cancellationToken)
                       ?? throw new NotFoundException("The payment incident was not found.");
        incident.Resolve(actor, note, clock.UtcNow.UtcDateTime);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var attempt = await attempts.GetAsync(incident.AttemptId, cancellationToken)
                      ?? throw new NotFoundException("The payment attempt was not found.");
        return PaymentIncidentDto.From(incident, attempt);
    }

    public async Task<PaymentVerificationResponse> VerifyAsync(
        Guid id,
        string actor,
        PaymentIncidentVerifyRequest request,
        CancellationToken cancellationToken = default)
    {
        var note = PaymentIncident.NormalizeNote(request.Note);
        if (string.IsNullOrWhiteSpace(request.ProviderPaymentId) && request.ExternalReference is null)
        {
            throw new DomainValidationException("At least one provider reference is required.");
        }

        var incident = await incidents.GetAsync(id, cancellationToken)
                       ?? throw new NotFoundException("The payment incident was not found.");
        var attempt = await attempts.GetAsync(incident.AttemptId, cancellationToken)
                      ?? throw new NotFoundException("The payment attempt was not found.");
        if (request.ExternalReference is { } external &&
            external != attempt.AuthcraftAttemptId)
        {
            throw new ConflictException("The supplied external reference is not associated with this attempt.");
        }

        if (attempt.AuthcraftAttemptId is not { } authcraftAttemptId)
        {
            throw new ConflictException("The AuthCraft reference is still being recovered.");
        }

        AuthcraftVerificationResult? result = null;
        var evidence = string.Empty;
        var outcome = "unverified";
        var verificationStatus = PaymentVerificationOutcome.Rejected;
        CheckoutUnavailableException? unavailable = null;
        try
        {
            result = await client.VerifyAsync(
                authcraftAttemptId,
                request.ProviderPaymentId,
                request.ExternalReference,
                cancellationToken);
            outcome = result.Outcome;
            verificationStatus = PaymentVerificationOutcome.Accepted;
            evidence = JsonSerializer.Serialize(result.Attempt, JsonOptions);
            await settlement.ProcessAsync(attempt, result.Attempt, cancellationToken);
        }
        catch (Exception exception) when (exception is UpstreamServiceException or CheckoutSubmissionUnknownException)
        {
            evidence = exception.GetType().Name;
        }
        catch (CheckoutUnavailableException exception)
        {
            evidence = exception.GetType().Name;
            unavailable = exception;
        }

        var now = clock.UtcNow.UtcDateTime;
        verifications.Add(PaymentIncidentVerification.Record(
            incident,
            actor,
            request.ProviderPaymentId,
            request.ExternalReference,
            note,
            outcome,
            evidence,
            verificationStatus,
            now));
        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (result is null)
        {
            if (unavailable is not null)
            {
                throw unavailable;
            }

            throw new UpstreamServiceException("AuthCraft could not complete the verification.");
        }

        return new PaymentVerificationResponse(result.VerificationId, outcome, result.VerifiedAt);
    }

    public async Task<PaymentIncident> OpenAsync(
        MonthlyCheckoutAttempt attempt,
        PaymentIncidentReason reason,
        string? providerPaymentId,
        string evidence,
        CancellationToken cancellationToken = default)
    {
        var existing = await incidents.GetOpenAsync(attempt.Id, reason, providerPaymentId, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var incident = PaymentIncident.Create(
            attempt, reason, providerPaymentId, null, evidence, clock.UtcNow.UtcDateTime);
        incidents.Add(incident);
        return incident;
    }

    private string EncodeCursor(
        DateTime createdAt, Guid id, string? status, int pageSize)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Cursor(createdAt, id))));
        var signature = Sign($"{payload}|{CursorScope(status, pageSize)}");
        return $"{payload}.{signature}";
    }

    private Cursor? DecodeCursor(string? value, string? status, int pageSize)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var pieces = value.Split('.', 2);
            if (pieces.Length != 2 ||
                !CryptographicOperations.FixedTimeEquals(
                    Convert.FromBase64String(pieces[1]),
                    Convert.FromBase64String(Sign($"{pieces[0]}|{CursorScope(status, pageSize)}"))))
            {
                throw new DomainValidationException("The pagination cursor is invalid.");
            }

            var json = Encoding.UTF8.GetString(Convert.FromBase64String(pieces[0]));
            return JsonSerializer.Deserialize<Cursor>(json, JsonOptions)
                   ?? throw new DomainValidationException("The pagination cursor is invalid.");
        }
        catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException)
        {
            throw new DomainValidationException("The pagination cursor is invalid.");
        }
    }

    private string Sign(string value)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(settings.CursorSigningKey));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }

    private static string CursorScope(string? status, int pageSize) =>
        $"{(status ?? "open").Trim().ToLowerInvariant()}|{pageSize}";

    private sealed record Cursor(DateTime CreatedAt, Guid Id);
}

public sealed record PaymentIncidentVerifyRequest(
    [property: JsonPropertyName("providerPaymentId")] string? ProviderPaymentId,
    [property: JsonPropertyName("externalReference")] Guid? ExternalReference,
    [property: JsonPropertyName("note")] string? Note);

public sealed record PaymentIncidentResolveRequest(
    [property: JsonPropertyName("note")] string? Note);

public sealed record PaymentVerificationResponse(
    [property: JsonPropertyName("verificationId")] Guid VerificationId,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("verifiedAt")] DateTimeOffset VerifiedAt);

public sealed record PaymentIncidentListResponse(
    [property: JsonPropertyName("items")] IReadOnlyList<PaymentIncidentDto> Items,
    [property: JsonPropertyName("nextCursor")] string? NextCursor);

public sealed record PaymentIncidentDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("attemptId")] Guid AttemptId,
    [property: JsonPropertyName("externalReference")] Guid? ExternalReference,
    [property: JsonPropertyName("studentId")] int StudentId,
    [property: JsonPropertyName("period")] string Period,
    [property: JsonPropertyName("amount")] decimal Amount,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("providerPaymentId")] string? ProviderPaymentId,
    [property: JsonPropertyName("blockStatus")] string BlockStatus,
    [property: JsonPropertyName("blockedAt")] DateTime? BlockedAt,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("createdAt")] DateTime CreatedAt,
    [property: JsonPropertyName("resolvedAt")] DateTime? ResolvedAt,
    [property: JsonPropertyName("resolvedBy")] string? ResolvedBy,
    [property: JsonPropertyName("resolutionNote")] string? ResolutionNote)
{
    public static PaymentIncidentDto From(PaymentIncident incident, MonthlyCheckoutAttempt attempt) =>
        new(
            incident.Id, incident.AttemptId, attempt.AuthcraftAttemptId, incident.StudentId,
            incident.Period, incident.Amount, incident.Currency, incident.ProviderPaymentId,
            ContractBlockStatus(attempt.BlockStatus), attempt.BlockedAt,
            ContractReason(incident.Reason), incident.Status.ToString().ToLowerInvariant(),
            incident.CreatedAt, incident.ResolvedAt, incident.ResolvedBy, incident.ResolutionNote);

    private static string ContractBlockStatus(MonthlyCheckoutBlockStatus value) =>
        value == MonthlyCheckoutBlockStatus.ManualReview ? "manual_review" : value.ToString().ToLowerInvariant();

    private static string ContractReason(PaymentIncidentReason value) => value switch
    {
        PaymentIncidentReason.DuplicateCharge => "duplicate_charge",
        PaymentIncidentReason.AmountMismatch => "amount_mismatch",
        PaymentIncidentReason.CurrencyMismatch => "currency_mismatch",
        PaymentIncidentReason.ApplicationFailed => "application_failed",
        PaymentIncidentReason.CreationUnknown => "creation_unknown",
        PaymentIncidentReason.RefundOrChargeback => "refund_or_chargeback",
        _ => "other"
    };
}
