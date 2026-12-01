using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Ewallet.IntegrationTests.Fixtures;

public class EwalletApiFactory : WebApplicationFactory<Program>
{
  private const string TestIssuer = "Ewallet.Api";
  private const string TestAudience = "Ewallet.Client";
  private const string TestSigningKeyRaw = "TestingJwtSigningKeyMinimal32Bytes!!";

  protected override IHost CreateHost(IHostBuilder builder)
  {
    // Wajib di-set sebelum Program.cs memvalidasi JwtOptions
    Environment.SetEnvironmentVariable("Jwt__Issuer", TestIssuer);
    Environment.SetEnvironmentVariable("Jwt__Audience", TestAudience);
    Environment.SetEnvironmentVariable("Jwt__AccessTokenMinutes", "15");
    Environment.SetEnvironmentVariable(
      "Jwt__SigningKeyBase64",
      Convert.ToBase64String(Encoding.UTF8.GetBytes(TestSigningKeyRaw))
    );

    return base.CreateHost(builder);
  }

  protected override void ConfigureWebHost(IWebHostBuilder builder)
  {
    builder.UseEnvironment("Testing");
  }

  public string GenerateToken(long userId, string role, string? customSigningKey = null)
  {
    var keyBytes = Encoding.UTF8.GetBytes(customSigningKey ?? TestSigningKeyRaw);
    var key = new SymmetricSecurityKey(keyBytes);
    var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

    var claims = new[]
    {
      new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
      new Claim("role", role)
    };

    var token = new JwtSecurityToken(
      issuer: TestIssuer,
      audience: TestAudience,
      claims: claims,
      expires: DateTime.UtcNow.AddMinutes(15),
      signingCredentials: creds
    );

    return new JwtSecurityTokenHandler().WriteToken(token);
  }
}