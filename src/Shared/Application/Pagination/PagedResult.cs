namespace ModularMonolith.Shared.Application.Pagination;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, string? NextCursor);
