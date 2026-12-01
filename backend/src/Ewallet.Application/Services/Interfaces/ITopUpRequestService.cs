using Ewallet.Application.Common;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Services.Interfaces;

public interface ITopUpRequestService
{
  Task<Result<IReadOnlyList<TopUpResponse>>> GetAllAsync(CancellationToken cancellationToken);
}