using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ewallet.Application.Common;
using Ewallet.Application.DTOs;
using Ewallet.Application.Exceptions;
using Ewallet.Application.Abstractions;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services;
using Ewallet.Application.Services.Interfaces;
using Ewallet.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Ewallet.UnitTests.Application;

public class WalletServiceTests
{
  private readonly Mock<IUnitOfWork> _uowMock;
  private readonly Mock<IWalletRepository> _walletRepoMock;
  private readonly Mock<IPaymentMethodRepository> _paymentMethodRepoMock;
  private readonly Mock<IUserService> _userServiceMock;
  private readonly Mock<ITopUpRequestRepository> _topUpRepoMock;
  private readonly Mock<IIdempotencyRequestRepository> _idempotencyRepoMock;
  private readonly WalletService _service;

  public WalletServiceTests()
  {
    _uowMock = new Mock<IUnitOfWork>();
    _walletRepoMock = new Mock<IWalletRepository>();
    _paymentMethodRepoMock = new Mock<IPaymentMethodRepository>();
    _userServiceMock = new Mock<IUserService>();
    _topUpRepoMock = new Mock<ITopUpRequestRepository>();
    _idempotencyRepoMock = new Mock<IIdempotencyRequestRepository>();

    _service = new WalletService(
      _uowMock.Object,
      _walletRepoMock.Object,
      _paymentMethodRepoMock.Object,
      _userServiceMock.Object,
      _topUpRepoMock.Object,
      _idempotencyRepoMock.Object,
      NullLogger<WalletService>.Instance
    );
  }

  // Mencegah duplicate top-up saat request di-retry dengan Idempotency Key yang sama
  [Fact]
  public async Task RequestTopUpAsync_WhenIdempotencyKeyAlreadyCompletedWithSamePayload_ShouldReturnCachedResponse()
  {
    // Arrange
    long userId = 1;
    var idempotencyKey = Guid.NewGuid();
    var req = new TopUpRequestDto(PaymentMethodId: 1, Amount: 100_000m);
    var hash = ComputeExpectedHash(req);

    var cachedDto = new TopUpResponse(
      WalletId: 10,
      TopUpRequestId: 55,
      TransactionId: 101,
      ReferenceNo: "TOPUP-20261201-ABCDEF",
      PaymentMethodCode: "BCA_VA",
      PaymentMethodName: "BCA Virtual Account",
      ProviderReference: "VA-1234567890",
      Amount: 100_000m,
      Status: "PENDING",
      CreatedAtUtc: DateTime.UtcNow,
      ExpiresAtUtc: DateTime.UtcNow.AddHours(1)
    );

    var existingRecord = new IdempotencyRequest(userId, idempotencyKey, hash);
    existingRecord.Complete(JsonSerializer.Serialize(cachedDto, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    _idempotencyRepoMock
      .Setup(r => r.FindRequestAsync(userId, idempotencyKey, It.IsAny<CancellationToken>()))
      .ReturnsAsync(existingRecord);

    // Act
    var result = await _service.RequestTopUpAsync(userId, req, idempotencyKey, "corr-1", CancellationToken.None);

    // Assert
    Assert.True(result.IsSuccess);
    Assert.NotNull(result.Value);
    Assert.Equal(cachedDto.ReferenceNo, result.Value.ReferenceNo);
    _uowMock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never());
    _walletRepoMock.Verify(r => r.GetWalletResponseByUserIdAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never());
  }

  // Memastikan saldo bertambah akurat, mutasi tercatat, dan transaksi di-commit
  [Fact]
  public async Task ConfirmTopUpAsync_WhenValidPendingTopUp_ShouldIncreaseBalanceRecordMutationAndCommit()
  {
    // Arrange
    long topUpId = 102;
    long actorId = 1;
    long walletId = 10;

    _userServiceMock
      .Setup(s => s.GetUserByIdAsync(actorId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(Result<UserResponse?>.Success(CreateActiveUserResponse(actorId)));

    var tx = new Transaction("TOPUP-003", null, walletId, "TOPUP", 200_000m, "PENDING", "Top up", null);
    var pendingTopUp = new TopUpRequest(
      transactionId: 3,
      walletId: walletId,
      paymentMethodId: 1,
      amount: 200_000m,
      status: "PENDING",
      providerReference: "VA-003",
      expiresAtUtc: DateTime.UtcNow.AddMinutes(30),
      paidAtUtc: null
    );
    SetProperty(pendingTopUp, nameof(TopUpRequest.Transaction), tx);

    var wallet = new Wallet(actorId, "KW-000010", 50_000m, "ACTIVE", null);
    SetProperty(wallet, nameof(Wallet.Id), walletId);

    _topUpRepoMock
      .Setup(r => r.GetWithTransactionByIdAsync(topUpId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(pendingTopUp);

    _walletRepoMock
      .Setup(r => r.GetByIdAsync(walletId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(wallet);

    _walletRepoMock
      .Setup(r => r.GetWalletResponseByIdAsync(walletId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(new WalletResponse(
        Id: walletId,
        UserId: actorId,
        ReferenceNo: null,
        WalletNumber: "KW-000010",
        Balance: 250_000m,
        WalletStatus: "ACTIVE",
        UserStatus: "ACTIVE",
        CreatedAtUtc: DateTime.UtcNow,
        UpdatedAtUtc: DateTime.UtcNow
      ));

    // Act
    var result = await _service.ConfirmTopUpAsync(topUpId, actorId, "corr-8", CancellationToken.None);

    // Assert
    Assert.True(result.IsSuccess);
    Assert.NotNull(result.Value);
    Assert.Equal(250_000m, wallet.Balance);
    Assert.Equal("PAID", pendingTopUp.Status);
    Assert.Equal("SUCCESS", tx.Status);

    _uowMock.Verify(
      u => u.AddAsync(
        It.Is<WalletMutation>(m =>
          m.Direction == "IN" &&
          m.Amount == 200_000m &&
          m.BalanceBefore == 50_000m &&
          m.BalanceAfter == 250_000m),
        It.IsAny<CancellationToken>()),
      Times.Once());
    _uowMock.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once());
  }

  // Menjaga integritas saldo saat terjadi race condition / optimistic concurrency conflict
  [Fact]
  public async Task ConfirmTopUpAsync_WhenConcurrencyConflictOccurs_ShouldRollbackAndReturnConflictFailure()
  {
    // Arrange
    long topUpId = 103;
    long actorId = 1;
    long walletId = 10;

    _userServiceMock
      .Setup(s => s.GetUserByIdAsync(actorId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(Result<UserResponse?>.Success(CreateActiveUserResponse(actorId)));

    var tx = new Transaction("TOPUP-004", null, walletId, "TOPUP", 100_000m, "PENDING", "Top up", null);
    var pendingTopUp = new TopUpRequest(4, walletId, 1, 100_000m, "PENDING", "VA-004", DateTime.UtcNow.AddMinutes(30), null);
    SetProperty(pendingTopUp, nameof(TopUpRequest.Transaction), tx);

    var wallet = new Wallet(actorId, "KW-000010", 50_000m, "ACTIVE", null);
    SetProperty(wallet, nameof(Wallet.Id), walletId);

    _topUpRepoMock
      .Setup(r => r.GetWithTransactionByIdAsync(topUpId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(pendingTopUp);

    _walletRepoMock
      .Setup(r => r.GetByIdAsync(walletId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(wallet);

    _uowMock
      .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new ConcurrencyConflictException("Data telah diubah oleh proses lain.", new Exception("Simulated concurrency conflict")
    ));

    // Act
    var result = await _service.ConfirmTopUpAsync(topUpId, actorId, "corr-9", CancellationToken.None);

    // Assert
    Assert.False(result.IsSuccess);
    _uowMock.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once());
    _uowMock.Verify(u => u.ClearChangeTracker(), Times.Once());
    _uowMock.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never());
  }

  #region Helpers

  private static UserResponse CreateActiveUserResponse(long userId) => new(
    Id: userId,
    UserName: "andi",
    FullName: "Andi",
    Email: "andi@example.com",
    PhoneNumber: null,
    Status: "ACTIVE",
    Roles: ["User"],
    Wallet: null,
    CreatedAtUtc: DateTime.UtcNow,
    UpdatedAtUtc: null
  );

  private static string ComputeExpectedHash(TopUpRequestDto request)
  {
    var normalized = new
    {
      request.PaymentMethodId,
      Amount = request.Amount.ToString("F2", CultureInfo.InvariantCulture)
    };
    var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized));
    return Convert.ToHexString(SHA256.HashData(bytes));
  }

  private static void SetProperty<T>(T target, string propertyName, object? value)
  {
    var prop = typeof(T).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    prop?.SetValue(target, value);
  }

  #endregion
}