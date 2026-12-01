using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Ewallet.Api.Extensions;
using Ewallet.Application.DTOs;
using Ewallet.Application.Security;
using Ewallet.Application.Services.Interfaces;

namespace Ewallet.Api.Controllers;

[ApiController]
[Route("api/v1/users")]
[Authorize]
public sealed class UserController(IUserService service) : ControllerBase
{
  private readonly IUserService _service = service;

  [HttpGet("profile")]
  [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<UserResponse?>> GetProfile(CancellationToken cancellationToken)
  {
    var userId = GetCurrentUserId();
    if (userId is null) return Unauthorized();

    var result = await _service.GetUserByIdAsync(userId.Value, cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpPut("profile")]
  [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
  public async Task<ActionResult<UserResponse?>> UpdateProfile(
    [FromBody] UserUpdateRequest request,
    CancellationToken cancellationToken)
  {
    var userId = GetCurrentUserId();
    if (userId is null) return Unauthorized();

    var result = await _service.UpdateUserAsync(userId.Value, request, cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpGet("me/transactions")]
  [Authorize(Policy = AppPolicies.CanViewOwnTransactions)]
  [ProducesResponseType(typeof(PagedResponse<TransactionResponse>), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<PagedResponse<TransactionResponse>?>> GetMyTransactions(
    [FromQuery] TransactionFilterRequest filter,
    CancellationToken cancellationToken)
  {
    var userId = GetCurrentUserId();
    if (userId is null) return Unauthorized();

    var result = await _service.GetMyTransactionsAsync(userId.Value, filter, cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpGet("me/mutations")]
  [Authorize(Policy = AppPolicies.CanViewOwnMutations)]
  [ProducesResponseType(typeof(PagedResponse<WalletMutationResponse>), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<PagedResponse<WalletMutationResponse>?>> GetMyMutations(
    [FromQuery] WalletMutationFilterRequest filter,
    CancellationToken cancellationToken)
  {
    var userId = GetCurrentUserId();
    if (userId is null) return Unauthorized();

    var result = await _service.GetMyMutationsAsync(userId.Value, filter, cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpGet]
  [Authorize(Policy = AppPolicies.CanManageUsers)]
  [ProducesResponseType(typeof(PagedResponse<UserResponse>), StatusCodes.Status200OK)]
  public async Task<ActionResult<PagedResponse<UserResponse>>> GetAll(
    [FromQuery] UserFilterRequest filter,
    CancellationToken cancellationToken)
  {
    var result = await _service.GetAllUsersAsync(filter, cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpGet("summary")]
  [Authorize(Policy = AppPolicies.CanManageUsers)]
  [ProducesResponseType(typeof(UserSummary), StatusCodes.Status200OK)]
  public async Task<ActionResult<UserSummary?>> GetUserSummary(
    CancellationToken cancellationToken)
  {
    var result = await _service.GetUserSummaryAsync(cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpGet("{id:long}")]
  [Authorize(Policy = AppPolicies.CanManageUsers)]
  [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<UserResponse?>> GetById(
    [FromRoute] long id,
    CancellationToken cancellationToken)
  {
    var result = await _service.GetUserByIdAsync(id, cancellationToken);

    return result.ToActionResult(this);
  }

  [HttpPatch("{id:long}/status")]
  [Authorize(Policy = AppPolicies.CanManageUsers)]
  [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
  public async Task<ActionResult<UserResponse?>> UpdateStatus(
    [FromRoute] long id,
    [FromBody] UpdateUserStatusRequest request,
    CancellationToken cancellationToken)
  {
    var adminId = GetCurrentUserId();
    if (adminId is null) return Unauthorized();

    var result = await _service.UpdateUserStatusAsync(
      adminId.Value,
      id,
      request,
      HttpContext.TraceIdentifier,
      cancellationToken);

    return result.ToActionResult(this);
  }

  private long? GetCurrentUserId()
  {
    var subject = User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
    return long.TryParse(subject, out var userId) ? userId : null;
  }
}