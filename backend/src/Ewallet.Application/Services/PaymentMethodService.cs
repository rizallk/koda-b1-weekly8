using Ewallet.Application.Common;
using Ewallet.Application.DTOs;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services.Interfaces;

namespace Ewallet.Application.Services;

public sealed class PaymentMethodService(IPaymentMethodRepository repository) : IPaymentMethodService
{
  private readonly IPaymentMethodRepository _repository = repository;

  public async Task<Result<IReadOnlyList<PaymentMethodResponse>>> GetAllAsync(PaymentMethodFilterRequest filter, CancellationToken cancellationToken)
  {
    var paymentMethods = await _repository.GetAllAsync(filter, cancellationToken);

    var result = paymentMethods.Select(PaymentMethodResponse.FromModel).ToArray();

    return Result<IReadOnlyList<PaymentMethodResponse>>.Success(result);
  }
}