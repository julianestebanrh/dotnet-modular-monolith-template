# Testing Guide

Use the real infrastructure path where behavior depends on Postgres, Redis, middleware, or Outbox delivery.

## Integration fixture

`IntegrationTestFixture` starts its resources once per collection:

- `postgres:17-alpine`, including migrations at startup;
- `redis:7-alpine`;
- `WebApplicationFactory<Program>` for the full API in-process.

The first image pull can take time; CI warms both images before integration tests.

## Async effects and fakes

Outbox effects are asynchronous. Poll rather than asserting immediately:

```csharp
await PollUntil(
    () => fakeEmailSender.GetEmailsFor(email).Count > 0,
    timeout: TimeSpan.FromSeconds(5),
    interval: TimeSpan.FromMilliseconds(100));
```

`FakeEmailSender` captures each `EmailMessage` in memory as a `SentEmail` (`To`, `Subject`, `TextBody`, `HtmlBody`); inspect them through `SentEmails`. `MimeEmailSender` is replaced in integration tests, so real SMTP is never required. `FakeFeatureManager` provides per-test feature-flag toggles through `ConfigureTestServices`; do not depend on environment configuration.

Use `AdminTokenHelper` to get a bearer token from `IJwtService` during administrative setup. Do not use Login in setup; reserve it for authentication-flow tests.

## Isolation and focused assertions

The database is not reset between tests. Generate unique email addresses and user IDs. The `UserIsolation` query filter naturally partitions user data.

See [persistence and migrations](persistence-and-migrations.md) for timestamp assertion timing, [identity and security](identity-and-security.md) for behavior-level security tests, and [architecture misuse](../architecture/misuse-guide.md) for architecture-test rationale.
