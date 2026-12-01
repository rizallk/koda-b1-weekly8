using Ewallet.Application.Common;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Services.Interfaces;

public interface IPaymentMethodService
{
  Task<Result<IReadOnlyList<PaymentMethodResponse>>> GetAllAsync(PaymentMethodFilterRequest filter, CancellationToken cancellationToken);
}