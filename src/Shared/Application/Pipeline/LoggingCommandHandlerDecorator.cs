using System.Diagnostics;
using ErrorOr;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Shared.Application.Pipeline;

internal sealed partial class LoggingCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    ILogger<LoggingCommandHandlerDecorator<TCommand, TResult>> logger)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TCommand command, CancellationToken ct)
    {
        var commandName = typeof(TCommand).Name;
        var sw = Stopwatch.StartNew();

        var result = await inner.Handle(command, ct);

        sw.Stop();

        if (result.IsError)
            LogCommandFailed(logger, commandName, sw.ElapsedMilliseconds, ErrorCodes(result.Errors));
        else
            LogCommandSucceeded(logger, commandName, sw.ElapsedMilliseconds);

        return result;
    }

    // Codes only: descriptions are free text and can carry user data.
    private static string ErrorCodes(IReadOnlyList<Error> errors) => string.Join(",", errors.Select(e => e.Code));

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Command} failed in {ElapsedMs}ms: {ErrorCodes}")]
    private static partial void LogCommandFailed(ILogger logger, string command, long elapsedMs, string errorCodes);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Command} succeeded in {ElapsedMs}ms")]
    private static partial void LogCommandSucceeded(ILogger logger, string command, long elapsedMs);
}
