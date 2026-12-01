using Ewallet.Domain.Entities;

namespace Ewallet.UnitTests.Domain;

public class WalletTests
{
  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData(null!)]
  public void Constructor_WithInvalidWalletNumber_ShouldThrowArgumentException(string walletNumber)
  {
    // Arrange
    long userId = 1;
    decimal initialBalance = 50_000m;
    string status = "ACTIVE";

    // Act & Assert
    Assert.Throws<ArgumentException>(
      () => new Wallet(userId, walletNumber, initialBalance, status, DateTime.UtcNow)
    );
  }

  [Theory]
  [InlineData(-1)]
  [InlineData(-0.01)]
  [InlineData(-100_000)]
  public void Constructor_WithNegativeBalance_ShouldThrowArgumentOutOfRangeException(decimal negativeBalance)
  {
    // Arrange
    long userId = 1;
    string walletNumber = "KW-100001";
    string status = "ACTIVE";

    // Act & Assert
    Assert.Throws<ArgumentOutOfRangeException>(
      () => new Wallet(userId, walletNumber, negativeBalance, status, DateTime.UtcNow)
    );
  }

  [Theory]
  [InlineData(0)]
  [InlineData(250_000)]
  public void Constructor_WithValidParameters_ShouldInitializeWalletCorrectly(decimal initialBalance)
  {
    // Arrange
    long userId = 10;
    string walletNumber = "KW-100010";
    string status = "ACTIVE";
    var updatedAt = DateTime.UtcNow;

    // Act
    var wallet = new Wallet(userId, walletNumber, initialBalance, status, updatedAt);

    // Assert
    Assert.Equal(userId, wallet.UserId);
    Assert.Equal(walletNumber, wallet.WalletNumber);
    Assert.Equal(initialBalance, wallet.Balance);
    Assert.Equal(status, wallet.Status);
    Assert.Equal(updatedAt, wallet.UpdatedAtUtc);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  [InlineData(-50_000)]
  public void IncreaseBalance_WithZeroOrNegativeAmount_ShouldThrowArgumentOutOfRangeException(decimal invalidAmount)
  {
    // Arrange
    var wallet = new Wallet(1, "KW-100001", 100_000m, "ACTIVE", null);

    // Act & Assert
    Assert.Throws<ArgumentOutOfRangeException>(
      () => wallet.IncreaseBalance(invalidAmount)
    );
    Assert.Equal(100_000m, wallet.Balance);
  }

  [Fact]
  public void IncreaseBalance_WithValidAmount_ShouldAddBalanceAndUpdateTimestamp()
  {
    // Arrange
    var wallet = new Wallet(1, "KW-100001", 100_000m, "ACTIVE", null);
    decimal topUpAmount = 50_000m;

    // Act
    wallet.IncreaseBalance(topUpAmount);

    // Assert
    Assert.Equal(150_000m, wallet.Balance);
    Assert.NotNull(wallet.UpdatedAtUtc);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-100)]
  public void DecreaseBalance_WithZeroOrNegativeAmount_ShouldThrowArgumentOutOfRangeException(decimal invalidAmount)
  {
    // Arrange
    var wallet = new Wallet(1, "KW-100001", 100_000m, "ACTIVE", null);

    // Act & Assert
    Assert.Throws<ArgumentOutOfRangeException>(
      () => wallet.DecreaseBalance(invalidAmount)
    );
    Assert.Equal(100_000m, wallet.Balance);
  }

  [Fact]
  public void DecreaseBalance_WhenBalanceIsInsufficient_ShouldThrowInvalidOperationException()
  {
    // Arrange
    var wallet = new Wallet(1, "KW-100001", 50_000m, "ACTIVE", null);
    decimal transferAmount = 50_001m; // Edge case: selisih 1 dari saldo

    // Act & Assert
    Assert.Throws<InvalidOperationException>(
      () => wallet.DecreaseBalance(transferAmount)
    );
    Assert.Equal(50_000m, wallet.Balance);
  }

  [Theory]
  [InlineData(100_000, 40_000, 60_000)]
  [InlineData(100_000, 100_000, 0)] // Edge case: menguras seluruh saldo hingga 0
  public void DecreaseBalance_WithValidAmount_ShouldSubtractBalanceAndUpdateTimestamp(
    decimal initialBalance,
    decimal transferAmount,
    decimal expectedBalance)
  {
    // Arrange
    var wallet = new Wallet(1, "KW-100001", initialBalance, "ACTIVE", null);

    // Act
    wallet.DecreaseBalance(transferAmount);

    // Assert
    Assert.Equal(expectedBalance, wallet.Balance);
    Assert.NotNull(wallet.UpdatedAtUtc);
  }
}