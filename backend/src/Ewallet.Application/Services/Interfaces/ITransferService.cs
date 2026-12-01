using Ewallet.Application.Common;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Services.Interfaces;

public interface ITransferService
{
  Task<Result<TransactionResponse?>> TransferAsync(long actorUserId, TransferRequest transfer, Guid idempotencyKey, string? correlationId, CancellationToken cancellationToken);
}