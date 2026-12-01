using Ewallet.Api.Middlewares;
using Ewallet.Infrastructure.Identity;
using System.Threading.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.IdentityModel.Tokens.Jwt;
using EWallet.Infrastructure;
using Ewallet.Application.Security;
using Ewallet.Application;
using Ewallet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Ewallet.Infrastructure.Caching;
using Ewallet.Application.Abstractions;
using Microsoft.Extensions.Caching.Distributed;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddProblemDetails(
    option =>
    {
      option.CustomizeProblemDetails = context =>
      {
        context.ProblemDetails.Instance ??= context.HttpContext.Request.Path.Value;
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;

        var correlationId = context.HttpContext.GetCorrelationId();

        if (!string.IsNullOrEmpty(correlationId))
        {
          context.ProblemDetails.Extensions["correlationId"] = correlationId;
          context.HttpContext.Response.Headers[CorrelationIdMiddleware.HeaderName] = correlationId;
        }
      };
    }
);

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddHealthChecks()
  .AddDbContextCheck<AppDbContext>(
    name: "sql-server",
    tags: ["ready"]
  );


var jwtOption = builder.Configuration
    .GetSection(JwtOptions
    .SectionName).Get<JwtOptions>() ?? throw new InvalidOperationException("Konfigurasi JWT belum tersedia");

if (string.IsNullOrWhiteSpace(jwtOption.Issuer))
{
  throw new InvalidOperationException("Jwt: Issuer wajib diisi");
}

if (string.IsNullOrWhiteSpace(jwtOption.Audience))
{
  throw new InvalidOperationException("Jwt: Audience wajib diisi");
}

if (jwtOption.AccessTokenMinutes is < 1 or > 60)
{
  throw new InvalidOperationException("Jwt: ACCESS Token Minutes antara 1 - 60");
}
byte[] signingKeyBytes;
try
{
  signingKeyBytes = Convert.FromBase64String(jwtOption.SigningKeyBase64);
}
catch (FormatException e)
{
  throw new InvalidOperationException("Jwt: SigingKeyBase64 tidak menggunakan Base64 yg valid", e);
}

// HS256
if (signingKeyBytes.Length < 32)
{
  throw new InvalidOperationException("JWT signing key minimal harus 32 byte");
}

// ===== Business / Application Service
builder.Services.AddApplication();

// Redis
if (builder.Environment.IsEnvironment("Testing"))
{
  builder.Services.AddDistributedMemoryCache();
}
else
{
  builder.Services.AddRedisCaching(builder.Configuration);
}
builder.Services.AddScoped<ICacheService, RedisCacheService>();

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

builder.Services.AddCors(option =>
{
  option.AddPolicy("ReactClient", policy =>
  {
    policy.WithOrigins(allowedOrigins)
      .AllowAnyHeader()
      .AllowAnyMethod()
      .AllowCredentials()
      .WithExposedHeaders(CorrelationIdMiddleware.HeaderName);
  });
});

builder.Services.AddRateLimiter(option =>
{
  option.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

  // Default endpoint
  option.AddPolicy("default", context =>
  {
    var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

    return RateLimitPartition.GetFixedWindowLimiter(
          partitionKey: $"default:{ip}",
          factory: _ => new FixedWindowRateLimiterOptions
          {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(3),
            QueueLimit = 0,
            AutoReplenishment = true
          }
      );
  });

  // Spesific endpoints
  option.AddPolicy("auth-login", context =>
  {
    var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

    return RateLimitPartition.GetFixedWindowLimiter(
          partitionKey: $"login:{ip}",
          factory: _ => new FixedWindowRateLimiterOptions
          {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(3),
            QueueLimit = 0,
            AutoReplenishment = true
          }
      );
  });

  option.AddPolicy("auth-register", context =>
  {
    var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

    return RateLimitPartition.GetFixedWindowLimiter(
          partitionKey: $"register:{ip}",
          factory: _ => new FixedWindowRateLimiterOptions
          {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
            AutoReplenishment = true
          }
      );
  });

  option.AddPolicy("auth-refresh", context =>
  {
    var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

    return RateLimitPartition.GetFixedWindowLimiter(
          partitionKey: $"refresh:{ip}",
          factory: _ => new FixedWindowRateLimiterOptions
          {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(2),
            QueueLimit = 0,
            AutoReplenishment = true
          }
      );
  });

});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(option =>
    {
      option.MapInboundClaims = false;
      option.IncludeErrorDetails = false;
      option.TokenValidationParameters = new TokenValidationParameters
      {
        ValidateIssuer = true,
        ValidIssuer = jwtOption.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtOption.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(signingKeyBytes),
        RequireSignedTokens = true,
        ValidAlgorithms = [
              SecurityAlgorithms.HmacSha256
          ],
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.Zero,
        NameClaimType = JwtRegisteredClaimNames.Sub,
        RoleClaimType = "role"
      };
    });

builder.Services.AddAuthorizationBuilder()
  .AddPolicy(AppPolicies.CanManageUsers, policy =>
    policy.RequireRole(AppRoles.Admin))
  .AddPolicy(AppPolicies.CanViewAllTopUps, policy =>
    policy.RequireRole(AppRoles.Admin))

  .AddPolicy(AppPolicies.CanTopUp, policy =>
    policy.RequireRole(AppRoles.Customer))
  .AddPolicy(AppPolicies.CanTransfer, policy =>
    policy.RequireRole(AppRoles.Customer))
  .AddPolicy(AppPolicies.CanViewOwnMutations, policy =>
    policy.RequireRole(AppRoles.Customer))
  .AddPolicy(AppPolicies.CanViewOwnTransactions, policy =>
    policy.RequireRole(AppRoles.Customer))
  .AddPolicy(AppPolicies.CanManageOwnWallet, policy =>
    policy.RequireRole(AppRoles.Customer))

  .AddPolicy(AppPolicies.CanAccessProfile, policy =>
    policy.RequireRole(AppRoles.Admin, AppRoles.Customer));

// Resilience Pattern
if (builder.Environment.IsDevelopment())
{
  builder.Services
  .AddHttpClient("PaymentGateway", client =>
  {
    var baseUrl = builder.Configuration["ExternalServices:PaymentGateway:BaseUrl"];

    client.BaseAddress = new Uri(
          baseUrl ?? throw new InvalidOperationException(
              "PaymentGateway baseUrl belum tersedia"));
    client.Timeout = Timeout.InfiniteTimeSpan;
  })
  .AddStandardResilienceHandler(option =>
  {
    // Timeout
    option.TotalRequestTimeout.Timeout =
          TimeSpan.FromSeconds(12);
    // Retry
    option.AttemptTimeout.Timeout =
          TimeSpan.FromSeconds(3);
    option.Retry.MaxRetryAttempts = 2;
    option.Retry.Delay =
          TimeSpan.FromMilliseconds(500);
    option.Retry.UseJitter = true;
    option.Retry.DisableForUnsafeHttpMethods();

    // Circuit
    option.CircuitBreaker.FailureRatio = 0.5;
    option.CircuitBreaker.MinimumThroughput = 4;
    option.CircuitBreaker.SamplingDuration =
          TimeSpan.FromSeconds(20);
    option.CircuitBreaker.BreakDuration =
          TimeSpan.FromSeconds(10);
  });
}

var app = builder.Build();

await app.Services.InitializeDatabaseAsync();

app.UseExceptionHandler();

app.UseCorrelationId();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
  // Coba redis
  app.MapGet("/api/v1/dev/redis-test", async (
    IDistributedCache cache,
    CancellationToken ct) =>
  {
    const string key = "connection-test";
    const string message = "Redis connection successful";

    await cache.SetStringAsync(
      key,
      message,
      new DistributedCacheEntryOptions
      {
        AbsoluteExpirationRelativeToNow =
        TimeSpan.FromMinutes(5)
      },
      ct);

    var result = await cache.GetStringAsync(key, ct);

    if (result != message)
    {
      return Results.Problem(
        statusCode: 503,
        detail: "Redis verification failed.");
    }

    return Results.Ok(new
    {
      status = "Connected",
      key,
      value = result
    });
  });

  // Coba resilience
  app.MapGet("api/v1/demo/paymentgateway", async Task<IResult> (
       string? scenario, IHttpClientFactory factory, ILoggerFactory loggerFactory, CancellationToken ct
   ) =>
   {
     var logger = loggerFactory.CreateLogger("KodaStore.PaymentGateway");

     using var client = factory.CreateClient("PaymentGateway");
     try
     {
       var path = "/paymentgateway?scenario="
            + Uri.EscapeDataString(scenario ?? "normal");

       using var response = await client.GetAsync(path, ct);

       if (!response.IsSuccessStatusCode)
       {
         logger.LogWarning("PaymentGatrway returned {StatusCode}", (int)response.StatusCode);

         return Results.Problem(
              title: "PaymentGateway Unavailable",
              statusCode: 503);
       }

       var body = await response.Content.ReadAsStringAsync(ct);

       return Results.Content(body, "application/json");
     }
     catch (TimeoutRejectedException)
     {
       logger.LogWarning("PaymentGateway Request Time out");

       return Results.Problem(
            title: "PaymentGateway timeout",
            statusCode: 504
        );
     }
     catch (BrokenCircuitException)
     {
       logger.LogWarning("PaymentGateway circuit breaker is open");

       return Results.Problem(
            title: "PaymentGateway temporarily unavailable",
            statusCode: 503
        );
     }
     catch (HttpRequestException e)
     {
       logger.LogError(e, "PaymentGateway connection failed");
       return Results.Problem(
            title: "PaymentGateway connection failed",
            statusCode: 503);
     }

   }).AllowAnonymous();

  app.MapOpenApi();
  app.UseSwaggerUI(options =>
   {
     options.SwaggerEndpoint("/openapi/v1.json", "E-Wallet API v1");
     options.RoutePrefix = "swagger";

     options.DocumentTitle = "E-Wallet | API Documentation";

     options.EnableFilter();
   });
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseMiddleware<RequestTimingMiddleware>();

app.UseCors("ReactClient");

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("health/live",
  new HealthCheckOptions
  {
    Predicate = _ => false
  }
).AllowAnonymous();

app.MapHealthChecks("health/ready",
  new HealthCheckOptions
  {
    Predicate = check => check.Tags.Contains("ready")
  }
).AllowAnonymous();

app.MapControllers();

app.Run();


public partial class Program
{
}
