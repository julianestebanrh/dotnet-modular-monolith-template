using System.Text;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Storage;

internal static class StorageKey
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool IsValid(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        try
        {
            if (StrictUtf8.GetByteCount(key) > 1024) return false;
        }
        catch (EncoderFallbackException) { return false; }

        // Do not decode keys before storing them. Reject encoded separators/traversal as well, so a
        // proxy or a downstream URL decoder cannot change the meaning of an otherwise opaque key.
        var candidate = key;
        while (true)
        {
            if (candidate.Contains('\\') || candidate.Any(char.IsControl)
                || candidate.StartsWith('/') || (candidate.Length >= 2 && char.IsAsciiLetter(candidate[0]) && candidate[1] == ':')
                || candidate.Split('/').Any(s => s is "" or "." or "..")) return false;
            var decoded = Uri.UnescapeDataString(candidate);
            if (decoded == candidate) return true;
            if (decoded.Count(c => c == '/') != candidate.Count(c => c == '/')) return false;
            candidate = decoded;
        }
    }

    public static string WithPrefix(string key, FileStorageOptions options)
    {
        if (!IsValid(key)) throw new FileStorageException(FileStorageFailure.InvalidKey, options.Provider == "S3Compatible");
        return options.KeyPrefix.Length == 0 ? key : options.KeyPrefix + "/" + key;
    }
}
