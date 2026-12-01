using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Ewallet.Api.Middlewares;
using Ewallet.Application.DTOs;
using Ewallet.Application.Services.Interfaces;
using Ewallet.Application.Security;
using Ewallet.Api.Extensions;

namespace Ewallet.Api.Controllers;

[ApiController]
[Route("api/v1/wallets")]
[Authorize(Policy = AppPolicies.CanManageOwnWallet)]
public sealed class WalletController(IWalletService service, ILogger<WalletController> logger) : ControllerBase
{
  private readonly IWalletService _service = service;
  private readonly ILogger<WalletController> _logger = logger;

  [HttpGet("me")]
  [ProducesResponseType(typeof(WalletResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<WalletResponse?>> GetMyWallet(CancellationToken cancellationToken)
  {
    var userId = GetCurrentUserId();
    if (userId is null)
    {
      _logger.LogWarning("Akses GET wallet ditolak: claim user ID tidak ditemukan atau tidak valid.");
      return Unauthorized();
    }

    _logger.LogDebug("Mengambil data wallet untuk UserId {UserId}", userId.Value);

    var result = await _service.GetByUserIdAsync(userId.Value, cancellationToken);

    return result.ToActionResult(this);
  }

  // Lookup penerima sebelum transfer berdasarkan nomor wallet
  [HttpGet("lookup/{walletNumber}")]
  [ProducesResponseType(typeof(RecipientWalletResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<RecipientWalletResponse?>> LookupByWalletNumber(
    [FromRoute] string walletNumber,
    CancellationToken cancellationToken)
  {
    _logger.LogDebug("Mencari informasi penerima untuk nomor wallet {WalletNumber}", walletNumber);

    var result = await _service.GetRecipientByWalletNumberAsync(walletNumber, cancellationToken);

    return result.ToActionResult(this);
  }

  // Request Top Up Request milik user yang sedang login
  [HttpPost("me/topup")]
  [ProducesResponseType(typeof(TopUpResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<TopUpResponse?>> RequestTopUp(
    [FromBody] TopUpRequestDto request,
    [FromHeader(Name = "Idempotency-Key")] string? rawKey,
    CancellationToken cancellationToken)
  {
    if (!Guid.TryParse(rawKey, out var idempotencyKey)
      || idempotencyKey == Guid.Empty)
    {
      return BadRequest(new ProblemDetails
      {
        Title = "Invalid Idempotency-Key",
        Detail = "Idempotency-Key wajib berupa GUID.",
        Status = StatusCodes.Status400BadRequest
      });
    }

    // =====================================

    var correlationId = HttpContext.GetCorrelationId();
    var userId = GetCurrentUserId();
    if (userId is null)
    {
      _logger.LogWarning(
        "Permintaan top up ditolak (Unauthorized): claim user ID tidak valid. CorrelationId: {CorrelationId}",
        correlationId);
      return Unauthorized();
    }

    _logger.LogInformation(
      "Memproses permintaan top up untuk UserId {UserId}. CorrelationId: {CorrelationId}",
      userId.Value,
      correlationId);

    var result = await _service.RequestTopUpAsync(userId.Value, request, idempotencyKey, correlationId, cancellationToken);

    return result.ToActionResult(this);
  }

  // Top Up Confirm
  [HttpPost("topup/{topUpRequestId:long}/confirm")]
  [ProducesResponseType(typeof(WalletResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
  public async Task<ActionResult<WalletResponse?>> ConfirmTopUp(
    [FromRoute] long topUpRequestId,
    CancellationToken cancellationToken)
  {
    var correlationId = HttpContext.GetCorrelationId();
    var actorUserId = GetCurrentUserId();
    if (actorUserId is null)
    {
      _logger.LogWarning(
        "Konfirmasi top up {TopUpRequestId} ditolak (Unauthorized): claim actor ID tidak valid. CorrelationId: {CorrelationId}",
        topUpRequestId,
        correlationId);
      return Unauthorized();
    }

    _logger.LogInformation(
      "Memproses konfirmasi top up {TopUpRequestId} oleh ActorUserId {ActorUserId}. CorrelationId: {CorrelationId}",
      topUpRequestId,
      actorUserId.Value,
      correlationId);

    var result = await _service.ConfirmTopUpAsync(
      topUpRequestId,
      actorUserId.Value,
      correlationId,
      cancellationToken);

    return result.ToActionResult(this);
  }

  private long? GetCurrentUserId()
  {
    var subject = User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                  ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
    return long.TryParse(subject, out var userId) ? userId : null;
  }
}