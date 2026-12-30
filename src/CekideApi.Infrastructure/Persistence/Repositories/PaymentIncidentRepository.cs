using CekideApi.Application.Abstractions;
using CekideApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace CekideApi.Infrastructure.Persistence.Repositories;

public sealed class PaymentIncidentRepository(CekideDbContext context) : IPaymentIncidentRepository
{
    public Task<PaymentIncident?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        context.PaymentIncidents.FirstOrDefaultAsync(incident => incident.Id == id, cancellationToken);

    public Task<PaymentIncident?> GetOpenAsync(
        Guid attemptId,
        PaymentIncidentReason reason,
        string? providerPaymentId,
        CancellationToken cancellationToken = default) =>
        context.PaymentIncidents.FirstOrDefaultAsync(
            incident =>
                incident.AttemptId == attemptId &&
                incident.Reason == reason &&
                incident.ProviderPaymentId == providerPaymentId &&
                incident.Status == PaymentIncidentStatus.Open,
            cancellationToken);

    public async Task<IReadOnlyList<PaymentIncident>> ListOpenForAttemptAsync(
        Guid attemptId, CancellationToken cancellationToken = default) =>
        await context.PaymentIncidents
            .Where(incident =>
                incident.AttemptId == attemptId && incident.Status == PaymentIncidentStatus.Open)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PaymentIncident>> ListAsync(
        PaymentIncidentStatus? status,
        DateTime? beforeCreatedAt,
        Guid? beforeId,
        int take,
        CancellationToken cancellationToken = default)
    {
        var query = context.PaymentIncidents.AsQueryable();
        if (status is { } wanted)
        {
            query = query.Where(incident => incident.Status == wanted);
        }

        if (beforeCreatedAt is { } createdAt && beforeId is { } id)
        {
            query = query.Where(incident =>
                incident.CreatedAt < createdAt ||
                incident.CreatedAt == createdAt && incident.Id.CompareTo(id) < 0);
        }

        return await query
            .OrderByDescending(incident => incident.CreatedAt)
            .ThenByDescending(incident => incident.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public void Add(PaymentIncident incident) => context.PaymentIncidents.Add(incident);
}

public sealed class PaymentIncidentVerificationRepository(CekideDbContext context) :
    IPaymentIncidentVerificationRepository
{
    public void Add(PaymentIncidentVerification verification) =>
        context.PaymentIncidentVerifications.Add(verification);
}
