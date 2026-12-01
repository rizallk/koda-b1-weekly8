using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Ewallet.Api.Middlewares;
using Ewallet.Application.Security;
using Ewallet.Infrastructure.Persistence;
using Ewallet.IntegrationTests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ewallet.IntegrationTests.Endpoints;

public class WalletEndpointTests : IClassFixture<EwalletApiFactory>, IDisposable
{
  private readonly EwalletApiFactory _factory;
  private readonly HttpClient _client;

  public WalletEndpointTests(EwalletApiFactory factory)
  {
    _factory = factory;
    _client = factory.CreateClient(
      new WebApplicationFactoryClientOptions
      {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
      }
    );
  }

  // DATABASE, INTEGRASI ANTAR-LAYER & MIDDLEWARE (CorrelationId)
  [Fact]
  public async Task GetMyWallet_WhenWalletExistsInDatabase_ShouldReturn200AndCorrelationHeader()
  {
    // Arrange
    using var scope = _factory.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    var existingWallet = await db.Wallets
      .AsNoTracking()
      .FirstOrDefaultAsync();

    Assert.NotNull(existingWallet);

    var token = _factory.GenerateToken(existingWallet.UserId, AppRoles.Customer);
    var expectedCorrelationId = $"test-corr-{Guid.NewGuid():N}";

    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wallets/me");
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    request.Headers.Add(CorrelationIdMiddleware.HeaderName, expectedCorrelationId);

    // Act
    using var response = await _client.SendAsync(request);

    // Assert HTTP & Middleware CorrelationId
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.True(response.Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out var headerValues));
    Assert.Equal(expectedCorrelationId, headerValues.Single());

    // Assert kecocokan data antara Database dan Response API
    string content = await response.Content.ReadAsStringAsync();
    using var json = JsonDocument.Parse(content);

    Assert.Equal(existingWallet.Id, json.RootElement.GetProperty("id").GetInt64());
    Assert.Equal(existingWallet.WalletNumber, json.RootElement.GetProperty("walletNumber").GetString());
    Assert.Equal(existingWallet.Balance, json.RootElement.GetProperty("balance").GetDecimal());
  }

  // DATABASE MISS & PROBLEM DETAILS MIDDLEWARE
  [Fact]
  public async Task GetMyWallet_WhenWalletNotFoundInDatabase_ShouldReturn404WithProblemDetails()
  {
    // Arrange
    var token = _factory.GenerateToken(userId: 999_999, AppRoles.Customer);
    _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    // Act
    using var response = await _client.GetAsync("/api/v1/wallets/me");

    // Assert
    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

    string content = await response.Content.ReadAsStringAsync();
    using var json = JsonDocument.Parse(content);

    Assert.Equal(404, json.RootElement.GetProperty("status").GetInt32());
    Assert.True(json.RootElement.TryGetProperty("traceId", out _));
    Assert.True(json.RootElement.TryGetProperty("correlationId", out _));
  }

  // AUTHENTICATION: Tanpa Token
  [Fact]
  public async Task GetMyWallet_WithoutToken_ShouldReturn401Unauthorized()
  {
    // Act
    using var response = await _client.GetAsync("/api/v1/wallets/me");

    // Assert
    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  // AUTHENTICATION: Signature Token Tidak Valid
  [Fact]
  public async Task GetMyWallet_WithInvalidTokenSignature_ShouldReturn401Unauthorized()
  {
    // Arrange
    var forgedToken = _factory.GenerateToken(
      userId: 1,
      role: AppRoles.Customer,
      customSigningKey: "WrongSigningKeyThatMustFailValidation!!"
    );
    _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forgedToken);

    // Act
    using var response = await _client.GetAsync("/api/v1/wallets/me");

    // Assert
    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  // AUTHORIZATION: Role Admin Ditolak oleh Policy CanManageOwnWallet
  [Fact]
  public async Task GetMyWallet_WhenUserHasAdminRole_ShouldReturn403Forbidden()
  {
    // Arrange
    var adminToken = _factory.GenerateToken(userId: 1, AppRoles.Admin);
    _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

    // Act
    using var response = await _client.GetAsync("/api/v1/wallets/me");

    // Assert
    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  // HAK AKSES PENGGUNA: Isolasi Data Antar-Customer
  [Fact]
  public async Task GetMyWallet_WhenMultipleWalletsExist_ShouldOnlyReturnAuthenticatedUsersWallet()
  {
    // Arrange
    using var scope = _factory.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    var wallets = await db.Wallets
      .AsNoTracking()
      .OrderBy(w => w.Id)
      .Take(2)
      .ToListAsync();

    Assert.True(wallets.Count >= 2, "Minimal dibutuhkan 2 data wallet di database untuk menguji isolasi hak akses.");

    var userAWallet = wallets[0];
    var userBWallet = wallets[1];

    var userAToken = _factory.GenerateToken(userAWallet.UserId, AppRoles.Customer);
    _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userAToken);

    // Act
    using var response = await _client.GetAsync("/api/v1/wallets/me");

    // Assert: User A hanya menerima wallet miliknya sendiri, bukan milik User B
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    string content = await response.Content.ReadAsStringAsync();
    using var json = JsonDocument.Parse(content);

    Assert.Equal(userAWallet.UserId, json.RootElement.GetProperty("userId").GetInt64());
    Assert.Equal(userAWallet.WalletNumber, json.RootElement.GetProperty("walletNumber").GetString());
    Assert.NotEqual(userBWallet.WalletNumber, json.RootElement.GetProperty("walletNumber").GetString());
  }

  public void Dispose()
  {
    _client.Dispose();
  }
}