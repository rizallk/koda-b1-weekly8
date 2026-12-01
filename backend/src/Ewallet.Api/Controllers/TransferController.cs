using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Ewallet.Api.Extensions;
using Ewallet.Api.Middlewares;
using Ewallet.Application.DTOs;
using Ewallet.Application.Security;
using Ewallet.Application.Services.Interfaces;

namespace Ewallet.Api.Controllers;

[ApiController]
[Route("api/v1/transfers")]
[Authorize(Policy = AppPolicies.CanTransfer)]
public sealed class TransferController(ITransferService service) : ControllerBase
{
  private readonly ITransferService _service = service;

  [HttpPost]
  [ProducesResponseType(typeof(TransactionResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
  public async Task<ActionResult<TransactionResponse?>> Transfer(
    [FromBody] TransferRequest request, [FromHeader(Name = "Idempotency-Key")] string? rawKey,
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

    var actorUserId = GetCurrentUserId();
    if (actorUserId is null) return Unauthorized();

    var correlationId = HttpContext.GetCorrelationId();

    var result = await _service.TransferAsync(actorUserId.Value, request, idempotencyKey, correlationId, cancellationToken);

    return result.ToActionResult(this);
  }

  private long? GetCurrentUserId()
  {
    var subject = User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                  ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
    return long.TryParse(subject, out var userId) ? userId : null;
  }
}