using Microsoft.Extensions.Logging;
using Ewallet.Application.Common;
using Ewallet.Application.DTOs;
using Ewallet.Application.Exceptions;
using Ewallet.Application.Abstractions;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services.Interfaces;
using Ewallet.Domain.Entities;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Globalization;

namespace Ewallet.Application.Services;

public sealed class WalletService(
  IUnitOfWork uow,
  IWalletRepository walletRepository,
  IPaymentMethodRepository paymentMethodRepository,
  IUserService userService,
  ITopUpRequestRepository topUpRequestRepository,
  IIdempotencyRequestRepository idempotencyRequestRepository,
  ICacheService cacheService,
  ILogger<WalletService> logger) : IWalletService
{
  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

  private readonly IUnitOfWork _uow = uow;
  private readonly IWalletRepository _walletRepository = walletRepository;
  private readonly IPaymentMethodRepository _paymentMethodRepository = paymentMethodRepository;
  private readonly IUserService _userService = userService;
  private readonly ITopUpRequestRepository _topUpRequestRepository = topUpRequestRepository;
  private readonly IIdempotencyRequestRepository _idempotencyRequestRepository = idempotencyRequestRepository;
  private readonly ILogger<WalletService> _logger = logger;
  private readonly ICacheService _cacheService = cacheService;

  public async Task<Result<WalletResponse?>> GetByUserIdAsync(long userId, CancellationToken cancellationToken = default)
  {
    if (userId <= 0)
    {
      _logger.LogDebug("Validasi gagal pada GetByUserIdAsync: UserId {UserId} tidak valid.", userId);
      return Result<WalletResponse?>.Failure(ResultErrorType.Validation, "User ID tidak valid.");
    }

    var wallet = await _cacheService.GetOrCreateAsync(
       CacheKeys.WalletByUserId(userId),
       ct => _walletRepository.GetWalletResponseByUserIdAsync(userId, ct),
       TimeSpan.FromMinutes(3),
       cancellationToken);

    if (wallet is null)
    {
      _logger.LogDebug("Wallet tidak ditemukan untuk UserId {UserId}.", userId);
      return Result<WalletResponse?>.Failure(ResultErrorType.NotFound, "Wallet tidak ditemukan");
    }

    return Result<WalletResponse?>.Success(wallet);
  }

  public async Task<Result<WalletResponse?>> GetByIdAsync(long id, CancellationToken cancellationToken = default)
  {
    if (id <= 0)
    {
      _logger.LogDebug("Validasi gagal pada GetByIdAsync: WalletId {WalletId} tidak valid.", id);
      return Result<WalletResponse?>.Failure(ResultErrorType.Validation, "Wallet ID tidak valid");
    }

    var wallet = await _cacheService.GetOrCreateAsync(
      CacheKeys.WalletById(id),
      ct => _walletRepository.GetWalletResponseByIdAsync(id, ct),
      TimeSpan.FromMinutes(3),
      cancellationToken);

    if (wallet is null)
    {
      _logger.LogDebug("Wallet dengan ID {WalletId} tidak ditemukan.", id);
      return Result<WalletResponse?>.Failure(ResultErrorType.NotFound, "Wallet tidak ditemukan.");
    }

    return Result<WalletResponse?>.Success(wallet);
  }

  public async Task<Result<RecipientWalletResponse?>> GetRecipientByWalletNumberAsync(
    string walletNumber,
    CancellationToken cancellationToken = default)
  {
    if (string.IsNullOrWhiteSpace(walletNumber))
    {
      _logger.LogDebug("Validasi gagal pada GetRecipientByWalletNumberAsync: WalletNumber kosong.");
      return Result<RecipientWalletResponse?>.Failure(ResultErrorType.Validation, "Wallet number tidak boleh kosong");
    }

    var normalizedNumber = walletNumber.Trim();

    var recipient = await _cacheService.GetOrCreateAsync(
      CacheKeys.RecipientByWalletNumber(normalizedNumber),
      ct => _walletRepository.GetRecipientByWalletNumberAsync(normalizedNumber, ct),
      TimeSpan.FromMinutes(15),
      cancellationToken);

    if (recipient is null)
    {
      _logger.LogDebug("Penerima dengan nomor wallet {WalletNumber} tidak ditemukan.", walletNumber);
      return Result<RecipientWalletResponse?>.Failure(ResultErrorType.Validation, "Wallet tidak ditemukan");
    }

    return Result<RecipientWalletResponse?>.Success(recipient);
  }

  public async Task<Result<TopUpResponse?>> RequestTopUpAsync(
    long userId,
    TopUpRequestDto req,
    Guid idempotencyKey,
    string? correlationId,
    CancellationToken cancellationToken = default)
  {
    // Idempotency checking
    var requestHash = ComputeRequestHash(req);
    var existing = await _idempotencyRequestRepository.FindRequestAsync(userId, idempotencyKey, cancellationToken);

    if (existing is not null) return EvaluateExistingRequest(existing, requestHash);

    var walletInfo = await _walletRepository.GetWalletResponseByUserIdAsync(userId, cancellationToken);

    if (walletInfo is null)
    {
      _logger.LogWarning(
        "Permintaan top up gagal: Wallet untuk UserId {UserId} tidak ditemukan. CorrelationId: {CorrelationId}",
        userId,
        correlationId);
      return Result<TopUpResponse?>.Failure(ResultErrorType.NotFound, "Wallet tidak ditemukan");
    }

    if (walletInfo.WalletStatus != "ACTIVE" || walletInfo.UserStatus != "ACTIVE")
    {
      _logger.LogWarning(
        "Permintaan top up ditolak untuk UserId {UserId}: Status Wallet ({WalletStatus}) atau User ({UserStatus}) tidak ACTIVE. CorrelationId: {CorrelationId}",
        userId,
        walletInfo.WalletStatus,
        walletInfo.UserStatus,
        correlationId);
      return Result<TopUpResponse?>.Failure(ResultErrorType.Validation, "Wallet atau akun pengguna tidak berstatus ACTIVE");
    }

    var paymentMethod = await _paymentMethodRepository.GetByIdAsync(req.PaymentMethodId, cancellationToken);

    if (paymentMethod is null)
    {
      _logger.LogWarning(
        "Permintaan top up gagal untuk UserId {UserId}: PaymentMethodId {PaymentMethodId} tidak ditemukan. CorrelationId: {CorrelationId}",
        userId,
        req.PaymentMethodId,
        correlationId);
      return Result<TopUpResponse?>.Failure(ResultErrorType.NotFound, $"Payment method dengan ID {req.PaymentMethodId} tidak ditemukan.");
    }

    if (!paymentMethod.IsActive)
    {
      _logger.LogWarning(
        "Permintaan top up ditolak untuk UserId {UserId}: PaymentMethodId {PaymentMethodId} ({PaymentMethodName}) tidak aktif. CorrelationId: {CorrelationId}",
        userId,
        paymentMethod.Id,
        paymentMethod.Name,
        correlationId);
      return Result<TopUpResponse?>.Failure(ResultErrorType.Validation, $"Payment method dengan ID {paymentMethod.Id} tidak aktif.");
    }

    // Mengunci idempotency key dari race condition
    var idempotencyRecord = new IdempotencyRequest(userId, idempotencyKey, requestHash);

    try
    {
      await _uow.AddAsync(idempotencyRecord, cancellationToken);
      await _uow.SaveChangesAsync(cancellationToken);
    }
    catch (UniqueConstraintViolationException)
    {
      _uow.ClearChangeTracker();

      var concurrent = await _idempotencyRequestRepository.FindRequestAsync(userId, idempotencyKey, cancellationToken);

      if (concurrent is not null) return EvaluateExistingRequest(concurrent, requestHash);

      throw;
    }

    // Begin transaction utama
    await _uow.BeginTransactionAsync(cancellationToken);

    try
    {
      var referenceNo = $"TOPUP-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpper()}";

      var transaction = new Transaction(
        referenceNo,
        senderWalletId: null,
        receiverWalletId: walletInfo.Id,
        type: "TOPUP",
        req.Amount,
        status: "PENDING",
        description: $"Top up via {paymentMethod.Name}",
        completedAtUtc: null
      );

      await _uow.AddAsync(transaction, cancellationToken);
      await _uow.SaveChangesAsync(cancellationToken);

      var topUpRequest = new TopUpRequest(
        transaction.Id,
        walletInfo.Id,
        paymentMethod.Id,
        req.Amount,
        status: "PENDING",
        providerReference: $"VA-{Guid.NewGuid().ToString("N")[..10].ToUpper()}",
        expiresAtUtc: DateTime.UtcNow.AddHours(1),
        paidAtUtc: null
      );

      await _uow.AddAsync(topUpRequest, cancellationToken);
      await _uow.SaveChangesAsync(cancellationToken);

      var auditLog = new AuditLog(
        userId,
        transaction.Id,
        action: "TOPUP_REQUESTED",
        entityType: "TopUpRequest",
        entityId: topUpRequest.Id.ToString(),
        outcome: "SUCCESS",
        description: $"Permintaan top up sebesar {req.Amount:C0} dibuat dengan status PENDING.",
        correlationId
      );

      await _uow.AddAsync(auditLog, cancellationToken);
      await _uow.SaveChangesAsync(cancellationToken);

      var response = TopUpResponse.FromModel(topUpRequest, transaction, paymentMethod);
      idempotencyRecord.Complete(JsonSerializer.Serialize(response));


      // Commit
      await _uow.CommitTransactionAsync(cancellationToken);

      _logger.LogInformation(
        "Permintaan top up berhasil dibuat. TopUpRequestId: {TopUpRequestId}, ReferenceNo: {ReferenceNo}, UserId: {UserId}, WalletId: {WalletId}, Amount: {Amount}, PaymentMethodId: {PaymentMethodId}, CorrelationId: {CorrelationId}",
        topUpRequest.Id,
        transaction.ReferenceNo,
        userId,
        walletInfo.Id,
        req.Amount,
        paymentMethod.Id,
        correlationId);

      return Result<TopUpResponse?>.Success(response);
    }
    catch (Exception ex)
    {
      // Rollback
      await _uow.RollbackTransactionAsync(cancellationToken);
      _uow.ClearChangeTracker();

      _logger.LogError(
        ex,
        "Kesalahan sistem saat membuat permintaan top up untuk UserId {UserId} dengan nominal {Amount}; transaksi di-rollback. CorrelationId: {CorrelationId}",
        userId,
        req.Amount,
        correlationId);

      throw;
    }
  }

  public async Task<Result<WalletResponse?>> ConfirmTopUpAsync(
    long topUpRequestId,
    long actorUserId,
    string? correlationId,
    CancellationToken cancellationToken = default)
  {
    var actorResult = await _userService.GetUserByIdAsync(actorUserId, cancellationToken);

    if (!actorResult.IsSuccess || actorResult.Value is null)
    {
      _logger.LogWarning(
        "Konfirmasi top up {TopUpRequestId} gagal: ActorUserId {ActorUserId} tidak ditemukan. CorrelationId: {CorrelationId}",
        topUpRequestId,
        actorUserId,
        correlationId);
      return Result<WalletResponse?>.Failure(ResultErrorType.NotFound, $"User dengan ID {actorUserId} tidak ditemukan.");
    }

    if (actorResult.Value.Status != "ACTIVE")
    {
      _logger.LogWarning(
        "Konfirmasi top up {TopUpRequestId} ditolak: ActorUserId {ActorUserId} berstatus {ActorStatus} (bukan ACTIVE). CorrelationId: {CorrelationId}",
        topUpRequestId,
        actorUserId,
        actorResult.Value.Status,
        correlationId);
      return Result<WalletResponse?>.Failure(ResultErrorType.Validation, "Akun tidak berstatus ACTIVE untuk melakukan konfirmasi top up.");
    }

    // Begin transaction
    await _uow.BeginTransactionAsync(cancellationToken);
    var isCommitted = false;

    try
    {
      var topUpRequest = await _topUpRequestRepository.GetWithTransactionByIdAsync(topUpRequestId, cancellationToken);

      if (topUpRequest is null)
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _logger.LogWarning(
          "Konfirmasi top up gagal: TopUpRequestId {TopUpRequestId} tidak ditemukan. ActorUserId: {ActorUserId}, CorrelationId: {CorrelationId}",
          topUpRequestId,
          actorUserId,
          correlationId);
        return Result<WalletResponse?>.Failure(ResultErrorType.NotFound, $"Permintaan top up dengan ID {topUpRequestId} tidak ditemukan.");
      }

      if (topUpRequest.Status == "PAID" || topUpRequest.Transaction.Status == "SUCCESS")
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _logger.LogWarning(
          "Konfirmasi top up {TopUpRequestId} ditolak (Conflict): Transaksi {ReferenceNo} sudah berstatus PAID. ActorUserId: {ActorUserId}, CorrelationId: {CorrelationId}",
          topUpRequestId,
          topUpRequest.Transaction.ReferenceNo,
          actorUserId,
          correlationId);
        return Result<WalletResponse?>.Failure(ResultErrorType.Conflict, "Permintaan top up ini sudah lunas (PAID) dan tidak dapat diproses ulang.");
      }

      if (topUpRequest.Status != "PENDING")
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _logger.LogWarning(
          "Konfirmasi top up {TopUpRequestId} ditolak: Status saat ini {Status} tidak valid untuk konfirmasi. ActorUserId: {ActorUserId}, CorrelationId: {CorrelationId}",
          topUpRequestId,
          topUpRequest.Status,
          actorUserId,
          correlationId);
        return Result<WalletResponse?>.Failure(ResultErrorType.Validation, $"Status top up tidak valid untuk dikonfirmasi ({topUpRequest.Status}).");
      }

      if (topUpRequest.ExpiresAtUtc.HasValue && topUpRequest.ExpiresAtUtc.Value <= DateTime.UtcNow)
      {
        topUpRequest.MarkAsExpired();
        topUpRequest.Transaction.MarkAsFailed();

        var expiredLog = new AuditLog(
          actorUserId: actorUserId,
          transactionId: topUpRequest.TransactionId,
          action: "TOPUP_EXPIRED",
          entityType: "TopUpRequest",
          entityId: topUpRequest.Id.ToString(),
          outcome: "FAILED",
          description: $"Permintaan top up referensi {topUpRequest.Transaction.ReferenceNo} telah kedaluwarsa.",
          correlationId: correlationId);

        await _uow.AddAsync(expiredLog, cancellationToken);
        await _uow.SaveChangesAsync(cancellationToken);
        await _uow.CommitTransactionAsync(cancellationToken);
        isCommitted = true;

        _logger.LogWarning(
          "Konfirmasi top up {TopUpRequestId} (ReferenceNo: {ReferenceNo}) gagal karena kedaluwarsa pada {ExpiresAtUtc}. Status diubah ke EXPIRED. CorrelationId: {CorrelationId}",
          topUpRequestId,
          topUpRequest.Transaction.ReferenceNo,
          topUpRequest.ExpiresAtUtc,
          correlationId);

        return Result<WalletResponse?>.Failure(ResultErrorType.Validation, "Permintaan top up sudah kedaluwarsa (EXPIRED).");
      }

      var wallet = await _walletRepository.GetByIdAsync(topUpRequest.WalletId, cancellationToken);

      if (wallet is null || wallet.Status != "ACTIVE")
      {
        topUpRequest.MarkAsFailed();
        topUpRequest.Transaction.MarkAsFailed();

        var failedLog = new AuditLog(
          actorUserId: actorUserId,
          transactionId: topUpRequest.TransactionId,
          action: "TOPUP_FAILED",
          entityType: "TopUpRequest",
          entityId: topUpRequest.Id.ToString(),
          outcome: "FAILED",
          description: $"Konfirmasi top up referensi {topUpRequest.Transaction.ReferenceNo} gagal karena wallet tidak ACTIVE.",
          correlationId: correlationId);

        await _uow.AddAsync(failedLog, cancellationToken);
        await _uow.SaveChangesAsync(cancellationToken);
        await _uow.CommitTransactionAsync(cancellationToken);
        isCommitted = true;

        _logger.LogWarning(
          "Konfirmasi top up {TopUpRequestId} (ReferenceNo: {ReferenceNo}) gagal: WalletId {WalletId} tidak ditemukan atau tidak ACTIVE. Status diubah ke FAILED. CorrelationId: {CorrelationId}",
          topUpRequestId,
          topUpRequest.Transaction.ReferenceNo,
          topUpRequest.WalletId,
          correlationId);

        return Result<WalletResponse?>.Failure(ResultErrorType.Validation, "Wallet tidak ditemukan atau tidak berstatus ACTIVE.");
      }

      var balanceBefore = wallet.Balance;
      wallet.IncreaseBalance(topUpRequest.Amount);
      var balanceAfter = wallet.Balance;

      topUpRequest.MarkAsPaid();
      topUpRequest.Transaction.MarkAsSuccess();

      var mutation = new WalletMutation(
        transactionId: topUpRequest.TransactionId,
        walletId: wallet.Id,
        direction: "IN",
        amount: topUpRequest.Amount,
        balanceBefore: balanceBefore,
        balanceAfter: balanceAfter);

      await _uow.AddAsync(mutation, cancellationToken);

      var auditLog = new AuditLog(
        actorUserId: actorUserId,
        transactionId: topUpRequest.TransactionId,
        action: "TOPUP_PAID",
        entityType: "Wallet",
        entityId: wallet.Id.ToString(),
        outcome: "SUCCESS",
        description: $"Top up referensi {topUpRequest.Transaction.ReferenceNo} berhasil dikonfirmasi.",
        correlationId: correlationId);

      await _uow.AddAsync(auditLog, cancellationToken);

      await _uow.SaveChangesAsync(cancellationToken);

      // Commit
      await _uow.CommitTransactionAsync(cancellationToken);
      isCommitted = true;

      _logger.LogInformation(
        "Konfirmasi top up berhasil. TopUpRequestId: {TopUpRequestId}, ReferenceNo: {ReferenceNo}, WalletId: {WalletId}, Amount: {Amount}, BalanceBefore: {BalanceBefore}, BalanceAfter: {BalanceAfter}, ActorUserId: {ActorUserId}, CorrelationId: {CorrelationId}",
        topUpRequestId,
        topUpRequest.Transaction.ReferenceNo,
        wallet.Id,
        topUpRequest.Amount,
        balanceBefore,
        balanceAfter,
        actorUserId,
        correlationId);

      var updatedWallet = await _walletRepository.GetWalletResponseByIdAsync(wallet.Id, cancellationToken);

      if (updatedWallet is null)
      {
        _logger.LogError(
          "Inkonsistensi data: WalletId {WalletId} tidak ditemukan setelah commit konfirmasi TopUpRequestId {TopUpRequestId}. CorrelationId: {CorrelationId}",
          wallet.Id,
          topUpRequestId,
          correlationId);
        return Result<WalletResponse?>.Failure(ResultErrorType.NotFound, "Wallet tidak ditemukan setelah pembaruan.");
      }

      return Result<WalletResponse?>.Success(updatedWallet);
    }
    catch (ConcurrencyConflictException ex)
    {
      if (!isCommitted)
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _uow.ClearChangeTracker();
      }

      _logger.LogWarning(
        ex,
        "Konflik konkurensi saat konfirmasi TopUpRequestId {TopUpRequestId} oleh ActorUserId {ActorUserId}; transaksi di-rollback. CorrelationId: {CorrelationId}",
        topUpRequestId,
        actorUserId,
        correlationId);

      return Result<WalletResponse?>.Failure(
        ResultErrorType.Conflict,
        ex.Message
      );
    }
    catch (Exception ex)
    {
      if (!isCommitted)
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _uow.ClearChangeTracker();
      }

      _logger.LogError(
        ex,
        "Kesalahan sistem saat konfirmasi TopUpRequestId {TopUpRequestId} oleh ActorUserId {ActorUserId}; transaksi di-rollback. CorrelationId: {CorrelationId}",
        topUpRequestId,
        actorUserId,
        correlationId);

      throw;
    }
  }

  // ========================= Method Helper

  private static string ComputeRequestHash(TopUpRequestDto request)
  {
    var normalizedRequest = new
    {
      request.PaymentMethodId,
      Amount = request.Amount.ToString("F2", CultureInfo.InvariantCulture),
    };

    var json = JsonSerializer.Serialize(normalizedRequest);

    var bytes = Encoding.UTF8.GetBytes(json);

    var hash = SHA256.HashData(bytes);

    return Convert.ToHexString(hash);
  }

  private static Result<TopUpResponse?> EvaluateExistingRequest(
    IdempotencyRequest existing,
    string requestHash)
  {
    if (existing.RequestHash != requestHash)
      return Result<TopUpResponse?>.Failure(
          ResultErrorType.Conflict,
          "Idempotency-Key sudah digunakan untuk payload yang berbeda.");

    if (existing.Status == "Completed" && existing.ResponseJson is not null)
    {
      var cachedResponse = JsonSerializer.Deserialize<TopUpResponse?>(
          existing.ResponseJson,
          JsonOptions);

      return Result<TopUpResponse?>.Success(cachedResponse);
    }

    return Result<TopUpResponse?>.Failure(
        ResultErrorType.Conflict,
        "Transaksi dengan Idempotency-Key ini sedang diproses.");
  }
}