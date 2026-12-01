using Ewallet.Domain.Entities;

namespace Ewallet.Application.Repositories;

public interface IIdempotencyRequestRepository
{
  Task<IdempotencyRequest?> FindRequestAsync(long userId, Guid key, CancellationToken ct);
}