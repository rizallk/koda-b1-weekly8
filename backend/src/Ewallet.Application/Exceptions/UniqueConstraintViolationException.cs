namespace Ewallet.Application.Exceptions;

public sealed class UniqueConstraintViolationException(string message, Exception innerException)
    : Exception(message, innerException);