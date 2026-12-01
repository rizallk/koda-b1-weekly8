using Ewallet.Application.Repositories;
using Ewallet.Domain.Entities;
using Ewallet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ewallet.Infrastructure.Repositories;

public sealed class IdempotencyRequestRepository(AppDbContext db) : IIdempotencyRequestRepository
{
  private readonly AppDbContext _db = db;

  public Task<IdempotencyRequest?> FindRequestAsync(long userId, Guid key, CancellationToken ct = default)
  {
    return _db.IdempotencyRequests.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId && x.Key == key, ct);
  }
}