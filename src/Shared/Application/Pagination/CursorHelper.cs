using System.Text;

namespace ModularMonolith.Shared.Application.Pagination;

public static class CursorHelper
{
    public static string Encode(DateTime createdAt, Guid id)
    {
        var raw = $"{createdAt.Ticks}:{id}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    public static (DateTime CreatedAt, Guid Id)? Decode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var separatorIndex = raw.IndexOf(':');
            if (separatorIndex < 0) return null;

            var ticksPart = raw[..separatorIndex];
            var idPart = raw[(separatorIndex + 1)..];

            if (!long.TryParse(ticksPart, out var ticks)) return null;
            if (!Guid.TryParse(idPart, out var id)) return null;

            return (new DateTime(ticks, DateTimeKind.Utc), id);
        }
        catch
        {
            return null;
        }
    }
}
