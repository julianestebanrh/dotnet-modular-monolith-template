using ErrorOr;
using Microsoft.AspNetCore.Http;

namespace ModularMonolith.Shared.Application.Extensions;

/// <summary>
/// Extension methods for mapping ErrorOr results to RFC 7807 Problem Details responses.
/// </summary>
public static class ErrorOrExtensions
{
    private const string BaseErrorUri = "https://errors.modularmonolith.dev";

    public static IResult ToProblemDetails<T>(this ErrorOr<T> errorOr)
    {
        if (!errorOr.IsError)
            throw new InvalidOperationException("Cannot convert a success result to Problem Details.");

        return MapErrors(errorOr.Errors);
    }

    /// <summary>
    /// Overload for use inside <c>.Match(_, errors => errors.ToProblemDetails())</c> callbacks
    /// where the error list is provided directly by ErrorOr's Match method.
    /// </summary>
    public static IResult ToProblemDetails(this IReadOnlyList<Error> errors) =>
        MapErrors(errors);

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult MapErrors(IReadOnlyList<Error> errors)
    {
        var firstError = errors.Count > 0 ? errors[0] : default;
        return firstError.Type switch
        {
            ErrorType.Validation => TypedResults.Problem(
                title: "Validation failed",
                statusCode: StatusCodes.Status400BadRequest,
                type: $"{BaseErrorUri}/validation",
                extensions: BuildExtensions(errors)),

            ErrorType.NotFound => TypedResults.Problem(
                title: firstError.Description,
                statusCode: StatusCodes.Status404NotFound,
                type: $"{BaseErrorUri}/not-found"),

            ErrorType.Conflict => TypedResults.Problem(
                title: firstError.Description,
                statusCode: StatusCodes.Status409Conflict,
                type: $"{BaseErrorUri}/conflict"),

            ErrorType.Unauthorized => TypedResults.Problem(
                title: firstError.Description,
                statusCode: StatusCodes.Status401Unauthorized,
                type: $"{BaseErrorUri}/unauthorized"),

            ErrorType.Forbidden => TypedResults.Problem(
                title: firstError.Description,
                statusCode: StatusCodes.Status403Forbidden,
                type: $"{BaseErrorUri}/forbidden"),

            _ => TypedResults.Problem(
                title: "An unexpected error occurred",
                statusCode: StatusCodes.Status500InternalServerError,
                type: $"{BaseErrorUri}/internal")
        };
    }

    private static Dictionary<string, object?> BuildExtensions(IReadOnlyList<Error> errors)
    {
        return new Dictionary<string, object?>
        {
            ["errors"] = errors.Select(e => new { code = e.Code, description = e.Description })
        };
    }
}
