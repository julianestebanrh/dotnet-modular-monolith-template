# Accept explicit registration conflicts and at-least-once email delivery

**Status:** Accepted

## Context

A security audit of authentication and delivery flagged two behaviors that look like defects but are deliberate trade-offs:

- `POST auth/register` answers an already-registered email with a specific conflict instead of the new-account response, so it can be used to test whether an email is registered. Login, forgot-password, resend-confirmation, reset-password and confirm-email are all enumeration-resistant; registration is not.
- Email handlers can send a message twice when the process crashes after SMTP accepted it but before the Inbox marker commits. Outbox delivery is at-least-once, and the Inbox is a deduplication optimization, not exactly-once delivery.

Alternatives considered: answering registration identically for existing emails and mailing the account owner instead (a new response contract, a new email template and a worse experience for people who already have an account), and a per-email delivery key with its own table so SMTP sends are deduplicated before sending (a new persistence concern for a risk that SMTP itself cannot make exactly-once).

## Decision

- Keep the explicit conflict on registration. The auth rate limiters, which partition by account email, bound how fast it can be probed.
- Keep at-least-once email delivery. Handlers stay idempotent where the effect is local state; a duplicate email in the crash window is accepted.

## Consequences

- A caller can learn whether an email is registered through `auth/register`. Revisit this if the product needs to hide membership (for example a sensitive-audience application): that change is a response-contract and template change, not a bug fix.
- In the crash window between SMTP acceptance and the Inbox marker, a user may receive a duplicate email. Confirmation and reset tokens remain valid for their lifetime, so a duplicate carries no extra privilege.
- Do not "fix" either behavior as part of an unrelated change; supersede this decision first.

## Evidence

- `RegisterCommandHandler`, `RegisterEndpoint`, `ProcessOutboxMessagesJob`, `InboxService`
- [Identity and security](../development/identity-and-security.md), [Module communication](../architecture/module-communication.md)
