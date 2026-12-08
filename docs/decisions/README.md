# Architecture Decision Records

Use this directory to record durable decisions that affect the repository beyond one implementation change. Decisions explain why a constraint exists; they complement, but never override, [`../../AGENTS.md`](../../AGENTS.md) or executable tests.

## When to add a decision

Add an ADR when choosing or materially changing an architectural boundary, persistence strategy, security posture, dependency policy, operational model, or other decision that future contributors would otherwise need to rediscover.

Do not add an ADR for routine implementation details already covered by a guide or test.

## Decisions

- [Render email from Liquid templates compiled from MJML](0001-email-templates-liquid-mjml.md)
- [Encrypt credential fields in Outbox payloads and redact them after delivery](0002-outbox-credential-field-encryption.md)
- [Provide file storage behind a byte-only port with Local and S3-compatible providers](0003-file-storage-port-and-seaweedfs.md)
<!--#if (IncludePdf)-->
- [Keep file generation optional, owner-defined and reference-only (Files and PDF)](0004-files-module-and-pdf-generation.md)
<!--#endif-->
<!--#if (SampleEnabled)-->
- [Demonstrate cross-module document delivery in an optional owner sample (Certificates)](0005-samples-certificates.md)
<!--#endif-->
- [Accept explicit registration conflicts and at-least-once email delivery](0006-accepted-registration-and-email-delivery-tradeoffs.md)
- [Retry Outbox messages with exponential backoff, dead-letter explicitly and replay only by an operator](0007-outbox-backoff-dead-letter-and-replay.md)
- [Rotate the JWT signing secret through validation-only previous secrets and a key id](0008-jwt-key-rotation-with-previous-secrets.md)
- [Require an authenticated user by default and list the anonymous surface explicitly](0009-deny-by-default-authorization.md)
- [Do not ship a dependency update bot configuration](0010-no-dependency-update-bot.md)

## Required fields

Create a descriptively named Markdown file and include:

- **Title** — the decision, not the meeting.
- **Status** — proposed, accepted, superseded, or deprecated.
- **Context** — the problem and constraints.
- **Decision** — the chosen approach.
- **Consequences** — benefits, costs, risks, and follow-up obligations.
- **Evidence** — links to the relevant code, guides, tests, or external rationale when needed.

## Template

```markdown
# <Decision title>

**Status:** Accepted

## Context

<Problem, constraints, and alternatives considered.>

## Decision

<Chosen approach and its boundaries.>

## Consequences

- <Benefit or obligation>
- <Trade-off or risk>

## Evidence

- <Relevant code, guide, test, or issue link>
```

When a decision changes a contractual rule, update `AGENTS.md` and the relevant tests or detailed guide in the same change.
