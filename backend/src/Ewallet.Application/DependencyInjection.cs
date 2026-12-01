using Ewallet.Application.Services.Interfaces;
using Ewallet.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Ewallet.Application;

public static class DependencyInjection
{
  public static IServiceCollection AddApplication(this IServiceCollection services)
  {
    services.AddScoped<IWalletService, WalletService>();
    services.AddScoped<ITransferService, TransferService>();
    services.AddScoped<ITransactionService, TransactionService>();
    services.AddScoped<IPaymentMethodService, PaymentMethodService>();
    services.AddScoped<ITopUpRequestService, TopUpRequestService>();

    return services;
  }
}