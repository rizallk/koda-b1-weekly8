using Ewallet.Application.Common;
using Ewallet.Application.DTOs;

namespace Ewallet.Application.Services.Interfaces;

public interface IAuthService
{
  Task<Result<AuthUserResponse>> RegisterAsync(
     RegisterRequest request, CancellationToken ct = default
 );

  Task<Result<AuthUserResponse>> LoginAsync(
      LoginRequest request, CancellationToken ct = default
  );
}