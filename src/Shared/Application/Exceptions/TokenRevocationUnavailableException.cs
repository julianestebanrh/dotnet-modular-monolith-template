namespace ModularMonolith.Shared.Application.Exceptions;

/// <summary>The access-token denylist could not be consulted or updated safely.</summary>
public sealed class TokenRevocationUnavailableException : Exception
{
    public TokenRevocationUnavailableException()
        : base("Token revocation is temporarily unavailable.")
    {
    }
}
