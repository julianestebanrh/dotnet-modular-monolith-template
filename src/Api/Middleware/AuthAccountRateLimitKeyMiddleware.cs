using System.Text;

namespace ModularMonolith.Api.Middleware;

/// <summary>
/// Extracts a per-account partition key from the request body BEFORE the rate
/// limiter runs, so the <c>"auth-policy"</c> rate limiter can key on the
/// targeted account instead of the source IP. Without this, an attacker
/// distributed across N source IPs gets N × <c>AuthPermitLimit</c> attempts
/// per window against a single victim account — credential stuffing trivially
/// bypasses the cap.
///
/// Why this is real middleware and not just inline logic in the rate-limiter
/// policy:
///   * <c>RateLimiterOptions.AddPolicy(name, ctx =&gt; ...)</c> partitions
///     SYNCHRONOUSLY. There is no hook to read the request body from inside
///     the partition callback.
///   * Even if there were, reading the body inside the callback would
///     consume the stream and break the endpoint's own model binding (the
///     command DTO would never deserialize).
///
/// What this middleware does:
///   1. Bails out for everything except POSTs to <c>/api/v*/auth/*</c> — the
///      only routes tagged with <c>.RequireRateLimiting("auth-policy")</c>.
///   2. Enables request body buffering (<c>HttpRequest.EnableBuffering</c>)
///      so the stream can be re-read by the endpoint after we touch it.
///   3. Reads up to <see cref="MaxBodyBytes"/> bytes (bounded — small auth
///      DTOs are &lt; 1 KB; 16 KB is enough headroom for any sensible shape).
///   4. Delegates parsing to <see cref="AuthAccountKeyExtractor"/> and stores
///      the normalized email in <c>HttpContext.Items["RateLimitAccountKey"]</c>.
///      The rate-limiter policy reads that key and falls back to IP when it
///      is missing (e.g. <c>/auth/refresh</c> has no <c>email</c> field).
///   5. Resets <c>Request.Body.Position = 0</c> so the endpoint's model binder
///      sees the full payload from the start.
///
/// Failure handling: the extractor never throws and the middleware swallows
/// every IO/parse error. The worst case is "we did not extract a key", which
/// silently falls back to IP partitioning — exactly the previous behaviour
/// for that one request. We never block or fail the request from this path.
/// </summary>
internal sealed class AuthAccountRateLimitKeyMiddleware(RequestDelegate next)
{
    /// <summary>
    /// <see cref="HttpContext.Items"/> slot the rate-limiter policy reads from.
    /// Public so the policy code in <c>RateLimitingExtensions</c> can reference
    /// it without a magic-string duplication.
    /// </summary>
    public const string AccountKeyItem = "RateLimitAccountKey";

    /// <summary>
    /// Hard cap on body bytes we will inspect. Auth DTOs are small (email +
    /// password, with optional userName / token / newPassword for ResetPassword).
    /// 16 KB is generous; anything larger is almost certainly abuse or a
    /// misconfigured client and we stop reading without buffering further.
    /// </summary>
    private const int MaxBodyBytes = 16 * 1024;

    /// <summary>
    /// True for the routes the <c>"auth-policy"</c> rate limiter is attached to.
    /// We avoid a regex here — <c>StartsWith("/api/v")</c> + <c>Contains("/auth/")</c>
    /// covers every versioned auth route the identity module exposes.
    /// </summary>
    private static bool IsAuthPath(PathString path) =>
        path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        && path.Value is not null
        && path.Value.Contains("/auth/", StringComparison.OrdinalIgnoreCase);

    public async Task InvokeAsync(HttpContext context)
    {
        if (HttpMethods.IsPost(context.Request.Method) && IsAuthPath(context.Request.Path))
        {
            await TryAttachAccountKeyAsync(context);
        }

        await next(context);
    }

    private static async Task TryAttachAccountKeyAsync(HttpContext context)
    {
        // EnableBuffering allows the endpoint's downstream model binder to re-read
        // the stream. Without it, the first consumer advances Position to the end and
        // every subsequent ReadAsync returns 0 bytes — LoginCommand would never
        // deserialize.
        context.Request.EnableBuffering();

        try
        {
            var buffer = new byte[MaxBodyBytes];
            var totalRead = 0;

            // Read up to MaxBodyBytes. If the body is larger, we stop here —
            // we still need to reset Position so the model binder reads the
            // full body.
            while (totalRead < MaxBodyBytes)
            {
                var read = await context.Request.Body.ReadAsync(
                    buffer.AsMemory(totalRead, MaxBodyBytes - totalRead),
                    context.RequestAborted);
                if (read == 0)
                    break;
                totalRead += read;
            }

            // Reset stream position so the endpoint's model binding can read
            // the body from the start. Critical: missing this turns the
            // LoginCommand parameter into a default (empty) record.
            context.Request.Body.Position = 0;

            if (totalRead == 0)
                return;

            var jsonBody = Encoding.UTF8.GetString(buffer, 0, totalRead);

            if (AuthAccountKeyExtractor.TryExtractEmail(jsonBody, out var email)
                && !string.IsNullOrEmpty(email))
            {
                context.Items[AccountKeyItem] = email;
            }
        }
        catch (Exception)
        {
            // Swallow. The contract is "worst case = no account key, fall back
            // to IP partitioning for THIS request". Blocking the request would
            // turn a misconfigured/malformed body into a denial-of-service for
            // every legitimate caller.
        }
    }
}