# Render email from Liquid templates compiled from MJML

**Status:** Accepted

## Context

Notifications sent plain-text bodies built by string replacement inside each handler, so it could not send HTML and every body was a code change. Requirements: HTML plus plain-text for every email, templates that are safe to render with user-supplied values, no new runtime dependency on Node, and module boundaries unchanged (Notifications is the only owner of `IEmailSender`).

## Decision

- `ITemplateRenderer` (port in `Shared/Application/Ports`) is implemented with Fluid in `Shared/Infrastructure`. Models are registered explicitly, there is no file provider and no `include`/`render`, execution is bounded, and HTML output is encoded while text output is not. Modules never reference the `Fluid` namespace (`TemplateBoundaryTests`).
- Each email has a hand-written `.txt.liquid` and an `.html.liquid` compiled from MJML sources. MJML runs only at build/CI time through `tools/email-templates/` (exact version, lockfile, `npm ci`); compiled output is committed and CI fails when it drifts.
- Notifications builds one `multipart/alternative` `MimeMessage` (text first, HTML second). SMTP through MailKit is the only transport; `SmtpSettings:Headers` accepts `X-` headers only, which covers Amazon SES over SMTP (`X-SES-CONFIGURATION-SET`).

## Consequences

- Adding an email means a model, three template files and a snapshot, and the pairing tests and CI check catch missing or orphaned files.
- Contributors who edit MJML need Node; contributors who do not edit templates never need it.
- API-based providers (SES API, SendGrid, ...) are out of scope; `IMimeMessageTransport` is the seam for them.
- Credentials in Outbox payloads and personal data in handler logs are handled separately by the hardening work.

## Evidence

- [Email templates guide](../development/email-templates.md)
- `src/Shared/Infrastructure/Templating/`, `src/Modules/Notifications/`, `tools/email-templates/`
- `TemplateBoundaryTests`, `EmailTemplateSnapshotTests`, `scripts/check-email-templates.sh`
