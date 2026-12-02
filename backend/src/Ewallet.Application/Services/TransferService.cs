using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ewallet.Application.Common;
using Ewallet.Application.DTOs;
using Ewallet.Application.Exceptions;
using Ewallet.Application.Abstractions;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services.Interfaces;
using Ewallet.Domain.Entities;

namespace Ewallet.Application.Services;

public sealed class TransferService(
  IWalletRepository walletRepository, IIdempotencyRequestRepository idempotencyRequestRepository,
  ICacheService cacheService,
  IUnitOfWork uow) : ITransferService
{
  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

  private readonly IUnitOfWork _uow = uow;
  private readonly IWalletRepository _walletRepository = walletRepository;
  private readonly IIdempotencyRequestRepository _idempotencyRequestRepository = idempotencyRequestRepository;
  private readonly ICacheService _cacheService = cacheService;

  public async Task<Result<TransactionResponse?>> TransferAsync(
    long actorUserId,
    TransferRequest req,
    Guid idempotencyKey,
    string? correlationId,
    CancellationToken cancellationToken = default)
  {
    // Idempotency checking
    var requestHash = ComputeRequestHash(req);
    var existing = await _idempotencyRequestRepository.FindRequestAsync(actorUserId, idempotencyKey, cancellationToken);

    if (existing is not null) return EvaluateExistingRequest(existing, requestHash);

    // Validasi
    if (req.SenderWalletId == req.ReceiverWalletId)
    {
      await LogRejectedTransferAsync(
        actorUserId: null,
        entityId: req.SenderWalletId.ToString(),
        description: "Tidak dapat melakukan transfer ke wallet sendiri.",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Validation,
        "Tidak bisa melakukan transfer ke akun sendiri.");
    }

    if (req.Amount <= 0)
    {
      await LogRejectedTransferAsync(
        actorUserId: null,
        entityId: req.SenderWalletId.ToString(),
        description: "Nominal transfer harus lebih dari 0.",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Validation,
        "Nominal transfer harus lebih dari 0.");
    }

    var senderWallet = await _walletRepository.GetByIdAsync(req.SenderWalletId, cancellationToken);
    var receiverWallet = await _walletRepository.GetByIdAsync(req.ReceiverWalletId, cancellationToken);

    var senderWalletInfo = await _walletRepository.GetWalletResponseByIdAsync(req.SenderWalletId, cancellationToken);
    var receiverWalletInfo = await _walletRepository.GetWalletResponseByIdAsync(req.ReceiverWalletId, cancellationToken);

    if (senderWallet is null || receiverWallet is null || senderWalletInfo is null || receiverWalletInfo is null)
    {
      await LogRejectedTransferAsync(
        actorUserId: senderWallet?.UserId,
        entityId: req.SenderWalletId.ToString(),
        description: "Wallet pengirim atau penerima tidak ditemukan.",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.NotFound,
        $"Wallet pengirim ({req.SenderWalletId}) atau penerima ({req.ReceiverWalletId}) tidak ditemukan.");
    }

    if (senderWallet.UserId != actorUserId)
    {
      await LogRejectedTransferAsync(
        actorUserId: actorUserId,
        entityId: req.SenderWalletId.ToString(),
        description: $"User ID {actorUserId} mencoba melakukan transfer menggunakan wallet milik user lain (WalletId: {req.SenderWalletId}).",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Forbidden,
        "Anda tidak memiliki akses untuk menggunakan wallet pengirim ini.");
    }

    // Mengecek status wallet
    if (senderWallet.Status != "ACTIVE" || receiverWallet.Status != "ACTIVE")
    {
      var reason = $"Status wallet tidak valid (Sender: {senderWallet.Status}, Receiver: {receiverWallet.Status}).";

      await RecordFailedTransferAsync(
        senderWallet: senderWallet,
        receiverWallet: receiverWallet,
        req: req,
        reason: reason,
        action: "TRANSFER_REJECTED",
        outcome: "REJECTED",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Validation,
        "Wallet pengirim dan penerima harus berstatus ACTIVE.");
    }

    // Mengecek status user
    if (senderWalletInfo.UserStatus != "ACTIVE" || receiverWalletInfo.UserStatus != "ACTIVE")
    {
      var reason = $"Status user tidak valid (Sender: {senderWalletInfo.UserStatus}, Receiver: {receiverWalletInfo.UserStatus}).";

      await RecordFailedTransferAsync(
        senderWallet: senderWallet,
        receiverWallet: receiverWallet,
        req: req,
        reason: reason,
        action: "TRANSFER_REJECTED",
        outcome: "REJECTED",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Validation,
        "User pengirim dan penerima harus berstatus ACTIVE.");
    }

    if (senderWallet.Balance < req.Amount)
    {
      var reason = "Saldo pengirim tidak mencukupi untuk melakukan transfer.";

      await RecordFailedTransferAsync(
        senderWallet: senderWallet,
        receiverWallet: receiverWallet,
        req: req,
        reason: reason,
        action: "TRANSFER_REJECTED",
        outcome: "REJECTED",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Validation,
        reason);
    }

    // Mengunci idempotency key dari race condition
    var idempotencyRecord = new IdempotencyRequest(actorUserId, idempotencyKey, requestHash);

    try
    {
      await _uow.AddAsync(idempotencyRecord, cancellationToken);
      await _uow.SaveChangesAsync(cancellationToken);
    }
    catch (UniqueConstraintViolationException)
    {
      _uow.ClearChangeTracker();

      var concurrent = await _idempotencyRequestRepository.FindRequestAsync(actorUserId, idempotencyKey, cancellationToken);

      if (concurrent is not null) return EvaluateExistingRequest(concurrent, requestHash);

      throw;
    }

    // Begin Transaction utama
    await _uow.BeginTransactionAsync(cancellationToken);
    var isCommitted = false;

    try
    {
      var senderBalanceBefore = senderWallet.Balance;
      var receiverBalanceBefore = receiverWallet.Balance;

      senderWallet.DecreaseBalance(req.Amount);
      receiverWallet.IncreaseBalance(req.Amount);

      var senderBalanceAfter = senderWallet.Balance;
      var receiverBalanceAfter = receiverWallet.Balance;

      var now = DateTime.UtcNow;
      var referenceNo = GenerateReferenceNo(now);

      var transaction = new Transaction(
        referenceNo: referenceNo,
        senderWalletId: senderWallet.Id,
        receiverWalletId: receiverWallet.Id,
        type: "TRANSFER",
        amount: req.Amount,
        status: "SUCCESS",
        description: string.IsNullOrWhiteSpace(req.Description)
          ? $"Transfer ke {receiverWallet.WalletNumber}"
          : req.Description.Trim(),
        completedAtUtc: now);

      await _uow.AddAsync(transaction, cancellationToken);
      await _uow.SaveChangesAsync(cancellationToken);

      var outMutation = new WalletMutation(
        transactionId: transaction.Id,
        walletId: senderWallet.Id,
        direction: "OUT",
        amount: req.Amount,
        balanceBefore: senderBalanceBefore,
        balanceAfter: senderBalanceAfter);

      var inMutation = new WalletMutation(
        transactionId: transaction.Id,
        walletId: receiverWallet.Id,
        direction: "IN",
        amount: req.Amount,
        balanceBefore: receiverBalanceBefore,
        balanceAfter: receiverBalanceAfter);

      await _uow.AddRangeAsync([outMutation, inMutation], cancellationToken);

      var auditLog = new AuditLog(
        actorUserId: senderWallet.UserId,
        transactionId: transaction.Id,
        action: "TRANSFER_CREATED",
        entityType: "Transaction",
        entityId: transaction.Id.ToString(),
        outcome: "SUCCESS",
        description: $"Transfer referensi {referenceNo} sebesar {req.Amount:N0} dari {senderWallet.WalletNumber} ke {receiverWallet.WalletNumber} berhasil.",
        correlationId: correlationId);

      await _uow.AddAsync(auditLog, cancellationToken);

      var response = TransactionResponse.FromModel(transaction);
      idempotencyRecord.Complete(JsonSerializer.Serialize(response));

      await _uow.SaveChangesAsync(cancellationToken);

      // Commit
      await _uow.CommitTransactionAsync(cancellationToken);
      isCommitted = true;

      // Invalidate cache redis
      await Task.WhenAll(
        _cacheService.RemoveAsync(CacheKeys.WalletById(senderWallet.Id), cancellationToken),
        _cacheService.RemoveAsync(CacheKeys.WalletByUserId(senderWallet.UserId), cancellationToken),
        _cacheService.RemoveAsync(CacheKeys.TransactionSummary(senderWallet.Id), cancellationToken),
        _cacheService.RemoveAsync(CacheKeys.WalletById(receiverWallet.Id), cancellationToken),
        _cacheService.RemoveAsync(CacheKeys.WalletByUserId(receiverWallet.UserId), cancellationToken),
        _cacheService.RemoveAsync(CacheKeys.TransactionSummary(receiverWallet.Id), cancellationToken)
      );

      return Result<TransactionResponse?>.Success(response);
    }
    catch (ConcurrencyConflictException)
    {
      if (!isCommitted)
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _uow.ClearChangeTracker();
      }

      await RecordFailedTransferAsync(
        senderWallet: senderWallet,
        receiverWallet: receiverWallet,
        req: req,
        reason: "Konflik pembaruan saldo secara bersamaan (Concurrency Conflict).",
        action: "TRANSFER_FAILED",
        outcome: "FAILED",
        correlationId: correlationId,
        cancellationToken: cancellationToken);

      return Result<TransactionResponse?>.Failure(
        ResultErrorType.Conflict,
        "Transfer gagal karena saldo sedang diproses oleh transaksi lain. Silakan coba lagi.");
    }
    catch
    {
      if (!isCommitted)
      {
        await _uow.RollbackTransactionAsync(cancellationToken);
        _uow.ClearChangeTracker();
      }

      throw;
    }
  }

  // ========================= Method Helper
  private static string GenerateReferenceNo(DateTime utcNow) =>
    $"TRF-{utcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpper()}";

  private async Task RecordFailedTransferAsync(
    Wallet senderWallet,
    Wallet receiverWallet,
    TransferRequest req,
    string reason,
    string action,
    string outcome,
    string? correlationId,
    CancellationToken cancellationToken)
  {
    var now = DateTime.UtcNow;
    var referenceNo = GenerateReferenceNo(now);

    var failedTransaction = new Transaction(
      referenceNo: referenceNo,
      senderWalletId: senderWallet.Id,
      receiverWalletId: receiverWallet.Id,
      type: "TRANSFER",
      amount: req.Amount,
      status: "FAILED",
      description: string.IsNullOrWhiteSpace(req.Description)
        ? $"Gagal transfer ke {receiverWallet.WalletNumber}: {reason}"
        : $"{req.Description.Trim()} (Gagal: {reason})",
      completedAtUtc: now);

    await _uow.AddAsync(failedTransaction, cancellationToken);
    await _uow.SaveChangesAsync(cancellationToken);

    var auditLog = new AuditLog(
      actorUserId: senderWallet.UserId,
      transactionId: failedTransaction.Id,
      action: action,
      entityType: "Transaction",
      entityId: failedTransaction.Id.ToString(),
      outcome: outcome,
      description: $"Transfer referensi {referenceNo} gagal: {reason}",
      correlationId: correlationId);

    await _uow.AddAsync(auditLog, cancellationToken);
    await _uow.SaveChangesAsync(cancellationToken);
  }

  private async Task LogRejectedTransferAsync(
    long? actorUserId,
    string? entityId,
    string description,
    string? correlationId,
    CancellationToken cancellationToken)
  {
    var rejectedLog = new AuditLog(
      actorUserId: actorUserId,
      transactionId: null,
      action: "TRANSFER_REJECTED",
      entityType: "Wallet",
      entityId: entityId,
      outcome: "REJECTED",
      description: description,
      correlationId: correlationId);

    await _uow.AddAsync(rejectedLog, cancellationToken);
    await _uow.SaveChangesAsync(cancellationToken);
  }

  private static string ComputeRequestHash(TransferRequest request)
  {
    var normalizedRequest = new
    {
      request.SenderWalletId,
      request.ReceiverWalletId,
      Amount = request.Amount.ToString("F2", CultureInfo.InvariantCulture),
      Description = string.IsNullOrWhiteSpace(request.Description)
            ? null
            : request.Description.Trim()
    };

    var json = JsonSerializer.Serialize(normalizedRequest);

    var bytes = Encoding.UTF8.GetBytes(json);

    var hash = SHA256.HashData(bytes);

    return Convert.ToHexString(hash);
  }

  private static Result<TransactionResponse?> EvaluateExistingRequest(
    IdempotencyRequest existing,
    string requestHash)
  {
    if (existing.RequestHash != requestHash)
      return Result<TransactionResponse?>.Failure(
          ResultErrorType.Conflict,
          "Idempotency-Key sudah digunakan untuk payload yang berbeda.");

    if (existing.Status == "Completed" && existing.ResponseJson is not null)
    {
      var cachedResponse = JsonSerializer.Deserialize<TransactionResponse>(
          existing.ResponseJson,
          JsonOptions);

      return Result<TransactionResponse?>.Success(cachedResponse);
    }

    return Result<TransactionResponse?>.Failure(
        ResultErrorType.Conflict,
        "Transaksi dengan Idempotency-Key ini sedang diproses.");
  }

}