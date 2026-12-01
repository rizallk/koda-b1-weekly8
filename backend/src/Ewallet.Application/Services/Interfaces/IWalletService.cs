using Ewallet.Application.Common;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Services.Interfaces;

public interface IWalletService
{
  Task<Result<WalletResponse?>> GetByUserIdAsync(long userId, CancellationToken cancellationToken = default);
  Task<Result<WalletResponse?>> GetByIdAsync(long id, CancellationToken cancellationToken = default);
  Task<Result<RecipientWalletResponse?>> GetRecipientByWalletNumberAsync(string walletNumber, CancellationToken cancellationToken = default);

  Task<Result<TopUpResponse?>> RequestTopUpAsync(
    long userId,
    TopUpRequestDto request,
    Guid idempotencyKey,
    string? correlationId,
    CancellationToken cancellationToken = default);

  Task<Result<WalletResponse?>> ConfirmTopUpAsync(
    long topUpRequestId,
    long actorUserId,
    string? correlationId,
    CancellationToken cancellationToken = default);
}