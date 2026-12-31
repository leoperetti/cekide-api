using CekideApi.Application.Abstractions;
using CekideApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace CekideApi.Infrastructure.Persistence.Repositories;

public sealed class MonthlyCheckoutAttemptRepository(CekideDbContext context) : IMonthlyCheckoutAttemptRepository
{
    public Task<MonthlyCheckoutAttempt?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        context.MonthlyCheckoutAttempts.FirstOrDefaultAsync(attempt => attempt.Id == id, cancellationToken);

    public Task<MonthlyCheckoutAttempt?> GetForStudentPeriodAsync(
        int studentId, string period, CancellationToken cancellationToken = default) =>
        context.MonthlyCheckoutAttempts
            .Where(attempt => attempt.StudentId == studentId && attempt.Period == period)
            .OrderByDescending(attempt => attempt.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<MonthlyCheckoutAttempt>> ListDueAsync(
        DateTime nowUtc, int limit = 100, CancellationToken cancellationToken = default) =>
        await context.MonthlyCheckoutAttempts
            .Where(attempt =>
                attempt.State != MonthlyCheckoutState.Rejected &&
                attempt.State != MonthlyCheckoutState.Cancelled &&
                attempt.NextAttemptAt != null && attempt.NextAttemptAt <= nowUtc)
            .OrderBy(attempt => attempt.NextAttemptAt)
            .ThenBy(attempt => attempt.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public void Add(MonthlyCheckoutAttempt attempt) => context.MonthlyCheckoutAttempts.Add(attempt);

    public void Remove(MonthlyCheckoutAttempt attempt) => context.MonthlyCheckoutAttempts.Remove(attempt);

    public void Discard(MonthlyCheckoutAttempt attempt) =>
        context.Entry(attempt).State = EntityState.Detached;
}
