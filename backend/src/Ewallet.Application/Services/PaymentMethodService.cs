using Ewallet.Application.Abstractions;
using Ewallet.Application.Common;
using Ewallet.Application.DTOs;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services.Interfaces;

namespace Ewallet.Application.Services;

public sealed class PaymentMethodService(IPaymentMethodRepository repository, ICacheService cacheService) : IPaymentMethodService
{
  private readonly IPaymentMethodRepository _repository = repository;
  private readonly ICacheService _cacheService = cacheService;

  public async Task<Result<IReadOnlyList<PaymentMethodResponse>>> GetAllAsync(PaymentMethodFilterRequest filter, CancellationToken cancellationToken)
  {
    var cacheKey = CacheKeys.PaymentMethods(filter);

    var result = await _cacheService.GetOrCreateAsync(
      cacheKey,
      async ct =>
      {
        var paymentMethods = await _repository.GetAllAsync(filter, ct);
        return paymentMethods.Select(PaymentMethodResponse.FromModel).ToArray();
      },
      TimeSpan.FromMinutes(30),
      cancellationToken);

    return Result<IReadOnlyList<PaymentMethodResponse>>.Success(result ?? []);
  }
}