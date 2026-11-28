namespace Hanys.Domain.Common;

/// <summary>Thrown when an operation would put a domain object into an invalid state.</summary>
public sealed class DomainValidationException(string message) : Exception(message);
