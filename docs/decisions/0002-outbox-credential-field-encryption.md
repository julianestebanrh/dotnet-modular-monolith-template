# Encrypt credential fields in Outbox payloads and redact them after delivery

**Status:** Accepted

## Context

Contracts events carry one-time credentials (email confirmation and password reset tokens) in `outbox_messages.content`, which stayed in plain text until the weekly cleanup and could also be echoed into `OutboxMessage.Error` through `ex.ToString()`. The default Data Protection key ring was local and ephemeral, so any encryption built on it would not survive restarts or multiple instances. Alternatives considered: Redis for the key ring (optional and evictable here), no encryption but shorter retention (still plain text at rest), and a separate secret store for tokens (a new cross-module dependency).

## Decision

- Persist the Data Protection key ring in `shared.data_protection_keys` (`SharedAuditDbContext`), with a fixed application name and optional certificate protection at rest.
- Mark credential properties of Contracts events with `[property: OutboxEncrypted]`. The save interceptor stores them as `enc:v1:<ciphertext>` inside the JSON content; the job decrypts before dispatch and replaces them with `[redacted]` once the message is processed or dead-lettered. Unprefixed in-flight messages are still read.
- `OutboxMessage.Error` records only exception type and attempt.
- Token lifetimes are explicit: 15 minutes for email confirmation and 60 minutes for password reset, through independent providers.

## Consequences

- Credentials are not readable from the database or backups of processed or pending Outbox rows, apart from the short window before processing (and then only as ciphertext).
- Losing the key ring or certificate makes pending encrypted rows undecryptable (runbook: Data Protection key loss).
- Rolling out the flag requires readers to be upgraded first.
- Email addresses and names remain in Outbox payloads and Identity data; this decision covers credentials only.
- A 15-minute confirmation window with `RequireConfirmedEmail` is covered by `POST auth/resend-confirmation`, which reuses the encrypted confirmation event.

## Evidence

- `OutboxPayloadProtector`, `ConvertDomainEventsToOutboxMessagesInterceptor`, `ProcessOutboxMessagesJob`
- `OutboxSafetyTests`, `OutboxPayloadProtectorTests`, `OutboxHardeningTests`, `IdentityTokenProviderTests`, `DataProtectionKeyRingTests`
- [Persistence and migrations](../development/persistence-and-migrations.md), [Identity and security](../development/identity-and-security.md), [runbooks](../operations/runbooks.md)
