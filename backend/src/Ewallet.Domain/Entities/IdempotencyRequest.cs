namespace Ewallet.Domain.Entities;

public sealed class IdempotencyRequest
{
  private IdempotencyRequest() { }

  public long UserId { get; private set; }
  public Guid Key { get; private set; }
  public string RequestHash { get; private set; } = string.Empty;
  public string Status { get; private set; } = string.Empty;
  public string? ResponseJson { get; private set; }
  public DateTimeOffset CreatedAtUtc { get; private set; }
  public DateTimeOffset? CompletedAtUtc { get; private set; }

  public IdempotencyRequest(long userId, Guid key, string requestHash)
  {
    UserId = userId;
    Key = key;
    RequestHash = requestHash;

    Status = "Processing";
    CreatedAtUtc = DateTimeOffset.UtcNow;
  }

  public void Complete(string responseJson)
  {
    ResponseJson = responseJson;
    Status = "Completed";
    CompletedAtUtc = DateTimeOffset.UtcNow;
  }
}