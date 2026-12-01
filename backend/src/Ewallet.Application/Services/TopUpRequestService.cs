using Ewallet.Application.Common;
using Ewallet.Application.DTOs;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services.Interfaces;

namespace Ewallet.Application.Services;

public sealed class TopUpRequestService(ITopUpRequestRepository repository) : ITopUpRequestService
{
  private readonly ITopUpRequestRepository _repository = repository;

  public async Task<Result<IReadOnlyList<TopUpResponse>>> GetAllAsync(CancellationToken cancellationToken)
  {
    var topUpRequests = await _repository.GetAllAsync(cancellationToken);

    var result = topUpRequests.Select(r => TopUpResponse.FromModel(r, r.Transaction, r.PaymentMethod)).ToArray();

    return Result<IReadOnlyList<TopUpResponse>>.Success(result);
  }
}