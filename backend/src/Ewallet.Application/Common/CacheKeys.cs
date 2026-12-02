using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Common;

public static class CacheKeys
{
  public static string PaymentMethods(PaymentMethodFilterRequest filter)
  {
    return $"payment-methods:list:{filter.IsActive?.ToString().ToLower() ?? "all"}";
  }

  public static string WalletByUserId(long userId) => $"wallet:user:{userId}";

  public static string WalletById(long walletId) => $"wallet:id:{walletId}";

  public static string RecipientByWalletNumber(string walletNumber) =>
    $"wallet:recipient:{walletNumber.Trim()}";

  public static string TransactionSummary(long walletId) =>
    $"transactions:summary:wallet:{walletId}";
}