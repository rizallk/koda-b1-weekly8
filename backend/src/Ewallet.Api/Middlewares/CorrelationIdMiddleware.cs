namespace Ewallet.Api.Middlewares;

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
  public const string HeaderName = "X-Correlation-ID";
  private const int MaxLength = 100;
  private readonly RequestDelegate _next = next;
  private readonly ILogger<CorrelationIdMiddleware> _logger = logger;

  public async Task InvokeAsync(HttpContext context)
  {
    var rawHeader = context.Request.Headers[HeaderName].FirstOrDefault();
    var trimmed = rawHeader?.Trim();

    var correlationId = IsValidCorrelationId(trimmed)
      ? trimmed!
      : Guid.NewGuid().ToString();

    context.Items[HeaderName] = correlationId;
    context.Response.Headers[HeaderName] = correlationId;

    using (_logger.BeginScope(new Dictionary<string, object>
    {
      ["CorrelationId"] = correlationId
    }))
    {
      await _next(context);
    }
  }

  private static bool IsValidCorrelationId(string? value)
  {
    if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
    {
      return false;
    }

    foreach (var ch in value)
    {
      // Hanya izinkan karakter ASCII yang terlihat (0x21 '!' hingga 0x7E '~')
      if (ch is < '\u0021' or > '\u007E')
      {
        return false;
      }
    }

    return true;
  }
}

public static class CorrelationIdMiddlewareExtensions
{
  public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app)
  {
    return app.UseMiddleware<CorrelationIdMiddleware>();
  }

  public static string? GetCorrelationId(this HttpContext context)
  {
    return context.Items.TryGetValue(CorrelationIdMiddleware.HeaderName, out var value)
      ? value as string
      : null;
  }
}