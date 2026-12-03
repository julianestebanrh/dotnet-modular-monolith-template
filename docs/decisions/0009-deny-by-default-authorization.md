# Require an authenticated user by default and list the anonymous surface explicitly

**Status:** Accepted

## Context

Each endpoint opted in to authorization with `RequireAuthorization(...)`. An endpoint added without it was public, and nothing failed to say so. Paths handled outside endpoint routing, such as the Hangfire dashboard middleware, and unmatched routes also depended on their own checks. An anonymous caller could additionally tell real routes from unknown ones, because unmatched routes answered 404 while protected ones answered 401.

Constraints: health probes must stay anonymous for orchestrators, the sign-in and password flows must stay anonymous, and OpenAPI/Scalar are Development-only tooling. Any change must fail loudly in tests, not silently in production.

Alternatives considered:

- **Keep opt-in authorization and add an architecture test that every endpoint declares it.** It covers endpoints but not middleware-handled paths or unmatched routes.
- **A global authorization filter or middleware of our own.** ASP.NET Core already provides the right mechanism in the fallback policy.
- **Leave unmatched routes as 404.** Simpler, but it keeps the route-enumeration signal.

## Decision

- `AuthorizationOptions.FallbackPolicy` requires an authenticated user. It applies to every endpoint without authorization metadata, to middleware-handled paths such as the Hangfire dashboard, and to unmatched routes.
- A public endpoint must say so with `.AllowAnonymous()`. The current anonymous surface is: `/health/live`, `/health/ready`, Development-only `/openapi/{documentName}.json` and `/scalar/v1/*`, and the auth flows (`login`, `register`, `refresh`, `confirm-email`, `resend-confirmation`, `forgot-password`, `reset-password`).
- `DenyByDefaultAuthorizationTests` pins that exact list against the mapped endpoints. Adding or removing an anonymous route fails the test until the list is reviewed in the same change.
- `PermissionAuthorizationPolicyProvider` inherits the fallback through the default provider, so permission policies do not replace it.

## Consequences

- Forgetting authorization on a new endpoint fails closed: the caller gets 401 instead of a public route.
- An anonymous request to an unmatched route now returns 401 instead of 404, so routes cannot be enumerated anonymously. An authenticated caller still gets 404. Clients that relied on a 404 for unknown routes must expect 401.
- Making an endpoint public is a deliberate two-step change (`AllowAnonymous()` plus the test list), which makes it visible in review.
- A reverse proxy or load balancer that probes anything other than the health endpoints needs credentials or an explicit `AllowAnonymous`.
- The fallback is a floor, not a replacement for permission checks: endpoints still declare the permission they need.
- Never remove the fallback to make a single endpoint public.

## Evidence

- `AuthorizationExtensions` (`AddAuthorizationWithPermissions`), `AllowAnonymous` calls on the health, OpenAPI/Scalar and auth endpoints
- `DenyByDefaultAuthorizationTests`, `HangfireDashboardAuthTests`
- [Identity and security](../development/identity-and-security.md), `AGENTS.md` security summary
