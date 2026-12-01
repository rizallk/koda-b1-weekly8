using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Ewallet.Api.Middlewares;

public sealed class GlobalExceptionHandler(
  ILogger<GlobalExceptionHandler> logger,
  IProblemDetailsService problemDetailsService) : IExceptionHandler
{
  private readonly ILogger<GlobalExceptionHandler> _logger = logger;
  private readonly IProblemDetailsService _problemDetailsService = problemDetailsService;

  public async ValueTask<bool> TryHandleAsync(
    HttpContext httpContext,
    Exception exception,
    CancellationToken cancellationToken)
  {
    if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
    {
      _logger.LogInformation(
        "Request dibatalkan oleh client. Method: {Method}, Path: {Path}, TraceId: {TraceId}",
        httpContext.Request.Method,
        httpContext.Request.Path,
        httpContext.TraceIdentifier);

      httpContext.Response.StatusCode = 499;
      return true;
    }

    var (statusCode, title, detail) = exception switch
    {
      BadHttpRequestException => (
        StatusCodes.Status400BadRequest,
        "Bad Request",
        "Format permintaan tidak valid."
      ),
      ArgumentException and not ArgumentNullException => (
        StatusCodes.Status400BadRequest,
        "Validation Error",
        exception.Message
      ),
      _ => (
        StatusCodes.Status500InternalServerError,
        "Internal Server Error",
        "Terjadi kesalahan pada sisi server."
      )
    };

    if (statusCode >= StatusCodes.Status500InternalServerError)
    {
      _logger.LogError(
        exception,
        "Unhandled server error. Method: {Method}, Path: {Path}, TraceId: {TraceId}",
        httpContext.Request.Method,
        httpContext.Request.Path,
        httpContext.TraceIdentifier);
    }
    else
    {
      _logger.LogWarning(
        exception,
        "Client/Domain validation error ({StatusCode}). Method: {Method}, Path: {Path}, TraceId: {TraceId}",
        statusCode,
        httpContext.Request.Method,
        httpContext.Request.Path,
        httpContext.TraceIdentifier);
    }

    httpContext.Response.StatusCode = statusCode;

    var problem = new ProblemDetails
    {
      Status = statusCode,
      Title = title,
      Detail = detail
    };

    var written = await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
    {
      HttpContext = httpContext,
      ProblemDetails = problem,
      Exception = exception
    });

    if (!written)
    {
      httpContext.Response.ContentType = "text/plain; charset=utf-8";
      await httpContext.Response.WriteAsync(detail, cancellationToken);
    }

    return true;
  }
}