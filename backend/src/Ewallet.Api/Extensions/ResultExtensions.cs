using Ewallet.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace Ewallet.Api.Extensions;

public static class ResultExtensiosn
{
  public static ActionResult<T> ToActionResult<T>(this Result<T> result, ControllerBase controller)
  {
    if (result.IsSuccess)
    {
      return controller.Ok(result.Value);
    }

    var error = result.Error!;

    return error.Type switch
    {
      ResultErrorType.Validation => controller.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Validation Error",
      detail: error.Message),

      ResultErrorType.NotFound => controller.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Resource Not Found",
        detail: error.Message),

      ResultErrorType.Conflict => controller.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Conflict",
        detail: error.Message),

      ResultErrorType.Forbidden => controller.Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Forbidden",
        detail: error.Message),

      ResultErrorType.Unauthorized => controller.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Unauthorized",
        detail: error.Message),

      _ => controller.Problem(
        statusCode: StatusCodes.Status500InternalServerError,
        title: "Internal Server Error",
        detail: error.Message)
    };
  }
}