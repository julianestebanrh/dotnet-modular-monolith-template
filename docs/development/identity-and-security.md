# Identity and Security

This guide preserves security behavior that can look redundant but protects against account enumeration, token theft, proxy spoofing, and accidental secret disclosure. Do not weaken a branch or response merely because its success response is unchanged.

## JWT and secrets

- Never put the JWT signing key in `appsettings.json`. In development, use `dotnet user-secrets set "JwtSettings:Secret" "your-key" --project src/Api`. In production, use the `JwtSettings__Secret` environment variable form.
- Sensitive settings in `appsettings.json` are placeholders or empty. Aspire injects connection strings.
- Startup validation (`ValidateOnStart`) requires a secret of at least 32 bytes, issuer and audience, and positive lifetimes.
- Keep `ClockSkew = TimeSpan.Zero`; adding a second validation context must retain it.
- Rotate the signing key without logging everyone out: set the new value in `JwtSettings:Secret` and move the old one to `JwtSettings:PreviousSecrets` (`JwtSettings__PreviousSecrets__0` in environment form). New tokens are signed only with `Secret` and carry a `kid` (first 16 hex characters of its SHA-256), while validation accepts `Secret` and every previous secret. Remove the old secret once `AccessTokenMinutes` has passed since the rollout. Startup validation allows at most 5 distinct previous secrets of at least 32 bytes, none equal to `Secret`. Refresh tokens are opaque database values and are unaffected by rotation; `JwtKeyRotationTests` covers the window and the retirement.
- Access lifetime defaults to `JwtSettings:AccessTokenMinutes` = 15 and refresh lifetime to `JwtSettings:RefreshTokenDays` = 7. Pass the configured refresh lifetime to `RefreshToken.Create`; never hardcode it.
- Authorization is deny-by-default: `AuthorizationOptions.FallbackPolicy` requires an authenticated user for every endpoint without authorization metadata, for the Hangfire dashboard middleware and for unmatched routes (an anonymous caller gets 401 instead of 404, so routes are not enumerable). Public endpoints opt out with `.AllowAnonymous()`: health probes, Development-only OpenAPI/Scalar and the anonymous auth flows. `DenyByDefaultAuthorizationTests` pins that exact list; never remove the fallback to make a new endpoint public.
- Permission claims are emitted one per permission. `HasPermission` must use `FindAll("permissions")`, not `FindFirst`.

## Email and password-reset tokens

- Email confirmation and password reset use independent Data Protection token providers. Defaults: confirmation 15 minutes, reset 60 minutes; configure with `IdentityTokens:EmailConfirmationMinutes` and `IdentityTokens:PasswordResetMinutes` (validated at startup, 1-1440).
- `SignIn.RequireConfirmedEmail` is `true`. A user who misses the 15-minute window requests a new link with `POST auth/resend-confirmation` (rate limited per account); shortening the window further increases reliance on that flow.
- Tokens travel in Outbox events as encrypted fields and are redacted after delivery; handlers never log email, user name or tokens (`EmailHandlerLoggingTests`).

## Anti-enumeration and lockout

- `ForgotPassword` always returns 204 whether or not the email exists.
- `POST auth/resend-confirmation` always returns an empty 204, whether the email is unknown, already confirmed, anonymized, or awaiting confirmation. Only an unconfirmed, non-anonymized user gets a new token, queued as the existing `EmailConfirmationRequestedEvent` through the Outbox. It uses the `auth-policy` limiter, which partitions by account email. Known gap: like `forgot-password`, unknown/confirmed accounts return before token generation and persistence, so a latency difference can still reveal that an email is registered and unconfirmed; the response itself is identical. A previously issued confirmation link stays valid until it expires, even after a new one is sent.
- Login always returns `Invalid credentials`. Its four rejection paths (`user is null`, unconfirmed email, locked account, invalid password) run real or dummy PBKDF2 verification so latency does not reveal account state. Tests: `AuthEndpointsTests.Login_WithUnconfirmedEmail_StillReturnsGenericError`, `Login_WithLockedOutAccount_StillReturnsGenericError`, `Login_WithInvalidPassword_Returns400WithGenericMessage`, and `Login_WithNonExistentEmail_Returns400WithSameGenericMessage`.
- Reset-password responses for a nonexistent email and an existing email with invalid/expired token are byte-identical `Identity.InvalidToken` responses. Reveal password-policy errors only after a real token validates. Tests: `ResetPassword_WithNonExistentEmail_ReturnsGenericInvalidTokenError`, `ResetPassword_WithExistingEmailAndGarbageToken_ReturnsByteIdenticalBodyToNonExistentEmailCase`, and `ResetPassword_WithValidTokenAndWeakPassword_ReturnsSpecificPasswordPolicyError`.
- Confirm-email applies the same collapse: an unknown email and an existing email with an invalid token return the identical `Identity.InvalidToken` body (`ConfirmEmail_WithExistingEmailAndGarbageToken_ReturnsByteIdenticalBodyToNonExistentEmailCase`).
- A successful password reset revokes every active refresh token of the user, so a stolen refresh session cannot outlive the old password (`ResetPassword_WithValidToken_RevokesExistingRefreshTokens`). Access tokens already issued remain valid until their short expiry.
- Lockout policy: five failed attempts, 15-minute lockout, enabled for new users, and confirmed email required. The handler checks lockout before password validation.
- `UserManager.CreateAsync` races with the database uniqueness index. Always check `IdentityResult.Succeeded` before subsequent work.

## Refresh tokens and logout

- Store refresh tokens in the database as `RefreshToken.HashToken(...)` SHA-256 hashes; never persist or query with the raw value.
- Successful refresh atomically revokes the old row, creates a new row, and issues a new JWT. `RefreshToken` carries PostgreSQL's `xmin` as a concurrency token, so concurrent refreshes of one token cannot both succeed: the losing writer gets the generic `InvalidRefreshToken` (`RefreshTokenConcurrencyTests`). The `xmin` migration is intentionally empty because it is a system column.
- Keep revoked-token reuse separate from natural expiry. A revoked token is a theft signal and revokes all active user tokens; an expired but unrevoked token rejects only itself. `AuthEndpointsTests.RefreshToken_Reuse_RevokesEntireFamily_SubsequentRefreshFails` and `RefreshToken_NaturalExpiry_DoesNotRevokeOtherActiveSessions` enforce the distinction.
- Logout revokes the presented refresh token only if `refreshToken.UserId == LogoutCommand.CallerUserId`; ownership mismatch still returns 204 to avoid an oracle. `AuthEndpointsTests.Logout_WithAnotherUsersRefreshToken_DoesNotRevokeIt` covers it.
- Logout also revokes the authenticated access token `jti` in PostgreSQL. `LogoutEndpoint` supplies `JwtId` and `JwtExpiresAt`; access-token revocation remains independent from refresh ownership. Past/current expiries are skipped. `JwtBearerEvents.OnTokenValidated` checks revocation after normal JWT validation and fails on a hit with `Token has been revoked.` (HTTP `401`). Missing/blank `jti` skips only this additional check; every other validator still applies.

## PostgreSQL access-token revocation

Identity owns `identity.revoked_access_tokens`: `jti` is the primary key (`varchar(36)`, matching the GUID issued by `JwtService`), with `expires_at_utc`, `revoked_at_utc` and an expiry index for cleanup. No query filter hides revocations. Revocations survive API and Redis restarts; Redis is only a disposable cache and has no role in authentication, login, refresh or logout.

`ITokenRevocationService` retains its name but is now **scoped**. `RevokeAsync` stages a row in the request's Identity DbContext; logout saves it and the owned refresh-token change in **one SaveChanges/implicit transaction**. Existing JTIs are success. A concurrent primary-key collision rolls back the save, detaches only the duplicate row and retries the refresh change after reloading it. Concurrent refresh-row xmin changes are reloaded and ownership/activity reevaluated. Unrelated persistence failures are not swallowed. A failed revocation insert cannot leave refresh revocation committed on its own.

Each otherwise valid authenticated request pays **one indexed primary-key existence query**, using `AsNoTracking` and `RequestAborted`. The checker is resolved from `HttpContext.RequestServices`, never captured in singleton bearer options. PostgreSQL failures propagate to the generic error handler, never granting authentication; there is no fail-open fallback or Redis-specific `503` mapping/deadline. Request-abort cancellation still propagates without an unhandled-error log.

Logout commands are idempotent, including concurrent executions. Once a successful logout has revoked the bearer token, a new HTTP request using that token is rejected with `401` before reaching logout; idempotent command retries do not bypass authentication. In-flight concurrent requests already authenticated can both complete with `204`.

Identity's `CleanupRevokedAccessTokensJob` runs daily and bulk-deletes only rows expired **more than one hour** ago, using `TimeProvider` and `ExecuteDeleteAsync`; it logs only the deleted count. JWT lifetime validation runs first with zero clock skew, so these rows cannot admit an expired token. The host registers `IdentityModule.RegisterIdentityRecurringJobs` on `ApplicationStarted`, mirroring Shared's registration pattern without Shared or another module referencing Identity. Monitor the job and table growth if scheduling is disabled.

Deploy the additive `AddRevokedAccessTokens` migration before enabling this code; do not roll back or edit shipped migrations. During a rolling upgrade from the old Redis denylist, avoid mixing old and new validators: drain old instances and invalidate outstanding access tokens (for example with an approved signing-key rotation), or implement a separately reviewed revocation backfill/transition before rollout. The new table does not automatically import existing Redis revocations. PostgreSQL backup/restore must preserve revocations with the rest of Identity; Redis eviction/persistence policy no longer affects token validity. Tests include `LogoutDenylistRecoveryTests`, `RevokedAccessTokenCleanupTests`, `RedisOutageAuthenticationTests` and `AuthEndpointsTests.AccessToken_IsRejectedAfterLogout`.

## Auditing sensitive inputs

Audit logging is default-on and serializes commands into `shared.audit_logs`. Any command property whose name contains `password`, `token`, `secret`, `apikey`, `passphrase`, `privatekey`, `credential`, `otp`, or `cvv` needs `[property: SensitiveData]`; extend `CredentialNameFragments` for a new credential category.

`SensitiveDataRedactor` does not recurse. A nested credential object leaks even if its inner property has the marker, so command properties must remain redactor-safe scalar values until recursion is implemented. `ISkipAudit` disables audit logging and both guards; it deliberately has no implementations. `AuditSafetyTests` enforces all three rules.

## Headers, HTTPS, and forwarded proxies

`UseProductionSecurityHeaders` runs after `UseProductionForwardedHeaders` and before response compression so errors receive headers too.

| Header / setting | Contract |
|---|---|
| `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy` | Always `nosniff`, `DENY`, and `no-referrer`. |
| CSP | Enforced outside Development; report-only in Development. |
| HSTS | Non-Development only: `max-age=63072000; includeSubDomains; preload`. Do not enable it in Development: a local proxy can make browsers cache HTTPS-only behavior for two years. |
| `AppSettings.BaseUrl` | In Production, startup requires an absolute `https://` URI because email links depend on it. Development, Staging, Docker, and Testing may use HTTP. |

Header tests: `SecurityHeaderExtensionsTests.BuildPolicy_Production_IncludesHsts`, `BuildPolicy_Production_HstsHeaderValue_ContainsPreloadAndPinnedMaxAge`, `BuildPolicy_Development_ExcludesHsts`, `HstsEmissionTests.*`, and `ProductionEnvironmentSecurityHeaderTests.*`. Base URL tests: `AppSettingsSchemeValidatorTests.IsValidHttpsInProduction_*` and `AppSettingsHttpsStartupValidationTests.ProductionWithHttpBaseUrl_*`.

An empty forwarded-header allowlist trusts every source; it does not trust none. In Production, `UseProductionForwardedHeaders` must fail closed unless `ForwardedHeaders:KnownProxies` or `ForwardedHeaders:KnownNetworks` has at least one entry. Do not add a silent opt-out.

```json
{ "ForwardedHeaders": { "KnownProxies": ["10.0.0.1"] } }
```

Equivalent environment variables are `ForwardedHeaders__KnownProxies__0=10.0.0.1` or `ForwardedHeaders__KnownNetworks__0=10.0.0.0/8`. Tests: `ForwardedHeadersExtensionsTests.DecideAction_*`, `UnconfiguredForwardedHeadersTests`, and `ForwardedHeadersStartupValidationTests`.

## Rate limiting

The global limiter and endpoint policy compose with AND semantics. All values come from configuration and test fixtures may override them.

| Policy | Partition | Default |
|---|---|---|
| `GlobalLimiter` | `RemoteIpAddress`, every request | 100 / 60 seconds |
| `auth-policy` | normalized body email, otherwise IP | 10 / 60 seconds |
| `admin-policy` | `sub`, then `NameIdentifier`, otherwise IP | 30 / 60 seconds |
| `export-policy` | `sub`, then `NameIdentifier`, otherwise IP | 5 / hour |

`AuthAccountRateLimitKeyMiddleware` runs after authentication/authorization immediately before `UseRateLimiter()`. It applies only to `POST /api/v*/auth/*`, buffers at most 16 KB, normalizes an email with `AuthAccountKeyExtractor.TryExtractEmail`, and writes `RateLimitAccountKey`. Email partitioning prevents distributed credential stuffing. `auth/refresh` has no email and intentionally falls back to IP; preserve that behavior.

The global IP key reflects the client only when forwarded headers trust a configured proxy. Without it, the limit still caps traffic but loses per-client isolation. Tests: `AuthAccountKeyExtractorTests.TryExtractEmail_*`, `AuthAccountRateLimitTests.*`, `AdminAndExportRateLimitTests.*`, and `RateLimiterPartitioningTests.*`.
