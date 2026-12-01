using Ewallet.Application.Common;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Services.Interfaces;

public interface IUserService
{
  Task<Result<UserResponse?>> UpdateUserAsync(
    long userId,
    UserUpdateRequest request,
    CancellationToken cancellationToken = default);
  Task<Result<PagedResponse<TransactionResponse>?>> GetMyTransactionsAsync(
    long userId,
    TransactionFilterRequest filter,
    CancellationToken cancellationToken = default);
  Task<Result<PagedResponse<WalletMutationResponse>?>> GetMyMutationsAsync(
    long userId,
    WalletMutationFilterRequest filter,
    CancellationToken cancellationToken = default);
  Task<Result<PagedResponse<UserResponse>>> GetAllUsersAsync(
    UserFilterRequest filter,
    CancellationToken cancellationToken = default);
  Task<Result<UserResponse?>> GetUserByIdAsync(
    long userId,
    CancellationToken cancellationToken = default);
  Task<Result<UserResponse?>> UpdateUserStatusAsync(
    long adminUserId,
    long targetUserId,
    UpdateUserStatusRequest request,
    string? correlationId,
    CancellationToken cancellationToken = default);
  Task<Result<UserSummary?>> GetUserSummaryAsync(CancellationToken cancellationToken = default);
}