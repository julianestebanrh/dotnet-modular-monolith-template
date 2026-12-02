using Microsoft.AspNetCore.Http;

namespace ModularMonolith.Shared.Application.Idempotency;

public static class IdempotencyKey
{
    public const string HeaderName = "Idempotency-Key";
    public const int MaxLength = 128;
    public const string InvalidKeyMessage = "The Idempotency-Key header must be a valid GUID.";

    // Accept all Guid.TryParse formats, including existing N/B/P/X clients. Store one canonical key.
    public static bool TryNormalize(string? value, out string key)
    {
        key = string.Empty;
        if (value is null || value.Length > MaxLength || !Guid.TryParse(value, out var guid))
            return false;
        key = guid.ToString("D");
        return true;
    }

    public static IResult InvalidKey() => Results.Problem(
        type: "https://tools.ietf.org/html/rfc9110#section-15.5.21",
        title: "Unprocessable Content",
        statusCode: StatusCodes.Status422UnprocessableEntity,
        detail: InvalidKeyMessage);
}
