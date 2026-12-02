using System.Diagnostics;
using ErrorOr;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Shared.Application.Pipeline;

internal sealed partial class QueryLoggingDecorator<TQuery, TResult>(
    IQueryHandler<TQuery, TResult> inner,
    ILogger<QueryLoggingDecorator<TQuery, TResult>> logger)
    : IQueryHandler<TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TQuery query, CancellationToken ct)
    {
        var queryName = typeof(TQuery).Name;
        var sw = Stopwatch.StartNew();

        var result = await inner.Handle(query, ct);

        sw.Stop();

        if (result.IsError)
            LogQueryFailed(logger, queryName, sw.ElapsedMilliseconds, ErrorCodes(result.Errors));
        else
            LogQuerySucceeded(logger, queryName, sw.ElapsedMilliseconds);

        return result;
    }

    // Codes only: descriptions are free text and can carry user data.
    private static string ErrorCodes(IReadOnlyList<Error> errors) => string.Join(",", errors.Select(e => e.Code));

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Query} failed in {ElapsedMs}ms: {ErrorCodes}")]
    private static partial void LogQueryFailed(ILogger logger, string query, long elapsedMs, string errorCodes);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Query} succeeded in {ElapsedMs}ms")]
    private static partial void LogQuerySucceeded(ILogger logger, string query, long elapsedMs);
}
