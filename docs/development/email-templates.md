# Email Templates

Notifications is the only module that sends email. Every message contains `multipart/alternative`: a `text/plain` part first and a `text/html` part second. Messages with attachments wrap that alternative body and the attachment parts in `multipart/mixed`. Both body parts are rendered from templates; no handler builds a body by string concatenation.

## Flow

```mermaid
flowchart LR
    Event[Contracts event from Outbox] --> Handler[Notifications event handler]
    Handler --> Composer[IEmailComposer]
    Composer --> Renderer[ITemplateRenderer - Fluid]
    Renderer --> Message[EmailMessage: text + HTML + optional attachments]
    Message --> Sender[IEmailSender - MimeEmailSender]
    Sender --> Factory[MimeMessageFactory: alternative body, mixed with attachments]
    Factory --> Transport[IMimeMessageTransport - SMTP via MailKit]
    Transport --> Smtp[(SMTP server / Mailpit in dev)]
```

Build-time path for the HTML templates:

```mermaid
flowchart LR
    Mjml[Templates/Mjml/*.mjml] --> Build[tools/email-templates npm run build]
    Build --> Html[Templates/*.html.liquid committed]
    Html --> Embedded[EmbeddedResource in the Notifications assembly]
    Html --> Ci[CI: scripts/check-email-templates.sh]
```

## How a message is built

1. A handler for a Contracts event builds a small typed model (`WelcomeEmailModel`, `EmailConfirmationModel`, `PasswordResetModel`, `DocumentDeliveryModel`).
2. `IEmailComposer` renders `<name>.txt.liquid` (plain text) and `<name>.html.liquid` (HTML) through `ITemplateRenderer` and returns an `EmailMessage`.
3. `IEmailSender.SendAsync(EmailMessage)` is implemented by `MimeEmailSender`. `MimeMessageFactory` creates one `MimeMessage`; `IMimeMessageTransport` (`SmtpMimeMessageTransport`, MailKit) only transports it.

`ITemplateRenderer` lives in `Shared/Application/Ports`; its Fluid implementation lives in `Shared/Infrastructure`. Modules must not reference the `Fluid` namespace (`TemplateBoundaryTests`).

## Template rules

- Templates are embedded resources with stable names (`templates/<name>.html.liquid`). There is no file provider and no `include`/`render` tag.
- Execution limits are bounded by default (`MaxSteps` 10000, `MaxRecursion` 10) and can be tuned in the `Templating` section of `appsettings.json`; both must stay positive or startup fails.
- Models are registered explicitly with `services.AddTemplateModel<T>()`. Templates read them as `{{ Model.UserName }}` (PascalCase). An undefined variable or property throws instead of rendering empty. Only the public properties of a registered model type are reachable, by exact name; the renderer uses its own allow-list member access (`AllowListMemberAccessStrategy`) with no reflection fallback, so a nested object that is not itself registered exposes nothing, not even through the `json` filter. Fluid 3's default strategy would expose it, which is why this is pinned by tests.
- Upgrading templates from Fluid 2 to 3 (`Fluid.Core` 3.0.1): public fields of a model are no longer readable (use properties); an unformatted `DateTime` prints `2026-01-02 03:04:05 UTC` instead of `...05Z` (use the `date` filter for a stable layout), and `DateTimeOffset`, `date: '%c'`, `join` without an argument, dictionary-to-string and `{% liquid echo %}` also changed. The templates shipped here only use strings, booleans and string lists, and their snapshot tests did not change.
- HTML renders with `HtmlEncoder.Create(UnicodeRanges.All)`, which escapes markup characters but keeps accented and non-Latin letters readable; text renders with no encoding. Never mark a value as safe/raw.
- Rendering is bounded by `MaxSteps` and `MaxRecursion`.
- Never log rendered bodies, tokens, or links that contain a token. Render errors carry only the template key and model type name.

## Adding or changing an email

1. Add `<name>.mjml` to `src/Modules/Notifications/Templates/Mjml/`. Put Liquid control flow inside `<mj-raw>`; shared layout comes from the partials in that folder through `mj-include`.
2. Write `<name>.txt.liquid` by hand in `src/Modules/Notifications/Templates/`. Keep a link on its own line.
3. Compile the HTML:

   ```bash
   cd tools/email-templates
   npm ci
   npm run build
   ```

   This writes `Templates/<name>.html.liquid`. Do not edit that file by hand; it is marked generated in `.gitattributes`.
4. Add the typed model, register it with `AddTemplateModel<T>()`, and add golden files under `tests/UnitTests/Notifications/Snapshots/` (`UPDATE_SNAPSHOTS=1` regenerates them; review the diff).

Each name must have a `.mjml`, a `.html.liquid`, and a `.txt.liquid`. The build script and the pairing tests in `EmailTemplateSnapshotTests` fail when any of the three is missing or orphaned.

## CI verification

`scripts/check-email-templates.sh` runs `npm ci`, recompiles every template, and fails when the compiled output differs from the committed files or when a file is missing or untracked. GitHub Actions (`setup-node` with `tools/email-templates/.nvmrc`) and the `Jenkinsfile` (`Email Templates` stage, Node on the agent) both run it. The MJML version is pinned exactly in `tools/email-templates/package.json` with a committed lockfile; upgrade it deliberately and commit the regenerated output in the same change.

## SMTP settings and custom headers

`SmtpSettings` binds from the `SmtpSettings` section. **Production requires a configured SMTP transport**: invalid settings fail application startup (`ValidateOnStart`), before the sender is used. A missing/blank host also throws at send time in Production if options validation was bypassed; it never acknowledges a skipped delivery as success.

### Production transport contract

| Setting | Production requirement |
|---|---|
| `Host` | Non-blank DNS hostname or IP address, not a URL or `host:port`. `localhost` is accepted for an operator-managed relay. |
| `FromEmail` | One bare email address with a valid domain/host part; no display name, address list or control characters. Put the display name in `FromName`. |
| `Port` | Integer from 1 through 65535 (default 587). |
| `Username`, `Password` | Both non-blank, or both empty. Empty credentials intentionally support approved unauthenticated relays; the transport skips authentication. Supply credentials through a secret store, never commit them. |
| `EnableSsl` | `true` (default) requires STARTTLS; `false` uses plaintext SMTP. Implicit TLS/SMTPS is not supported by this setting; choose a STARTTLS endpoint instead. |

The adopting team must provision a real provider or approved relay, authorize the sender/domain, select the provider's port and TLS/authentication policy, supply secrets, and monitor delivery failures and Outbox retries/dead letters. For unauthenticated relays, restrict network access and permitted senders at the relay. Validation checks configuration shape only: it does not connect to SMTP, verify credentials, certify network security or prove inbox delivery. SMTP connection, TLS, authentication and send failures propagate to the caller/Outbox retry path, not a successful no-send.

Startup transport errors are fixed messages that never repeat configured values:

- `SmtpSettings:Host must be a valid SMTP host in Production.`
- `SmtpSettings:FromEmail must be a single valid email address in Production.`
- `SmtpSettings:Port must be between 1 and 65535 in Production.`
- `SmtpSettings:Username and SmtpSettings:Password must both be non-blank or both be empty in Production.`

Multiple invalid fields produce multiple failures. Values that cannot bind to their types (for example a non-integer port or non-boolean `EnableSsl`) fail with `SmtpSettings contains an invalid configuration value; check setting types.` in every environment; raw binder exceptions and their value-bearing inner exceptions are not exposed. Correct the named fields/types in configuration or their `SmtpSettings__...` environment-variable overrides without copying secret values into logs or support tickets.

### Development and local mail catchers

Outside Production, an absent/blank `Host` still skips sending and logs only a warning with the recipient count; it does not log addresses, subjects or bodies. This is a development convenience, not a delivery guarantee. Development and the local Docker profile continue to support Mailpit (`localhost:1025`, `EnableSsl=false`, empty credentials). No TLS or authentication requirement is added for local mail catchers. Header and attachment-limit validation below remains active in **every** environment.

### Custom headers

`SmtpSettings:Headers` (empty by default in `src/Api/appsettings.json`) adds fixed headers to every message. Only names starting with `X-` are accepted (`^X-[A-Za-z0-9-]+$`); values must be non-empty, free of control characters, and at most 998 characters. Invalid settings fail application startup (`ValidateOnStart`) and the error never repeats the value.

Amazon SES over SMTP selects a configuration set with a header:

```json
{
  "SmtpSettings": {
    "Host": "email-smtp.<region>.amazonaws.com",
    "Headers": { "X-SES-CONFIGURATION-SET": "my-configuration-set" }
  }
}
```

Environment variables work the same way (`SmtpSettings__Headers__X-SES-CONFIGURATION-SET`) where the platform allows `-` in variable names; otherwise use `appsettings` or a secret-backed configuration file.

## Document emails with attachments

An owner module requests document delivery by saving `DocumentEmailRequestedEvent` through **its own Outbox**, in the same transaction as the business change. The event carries `OwnerModule`, recipient details, subject/message, `EmailFileReference(FileId, FileName)` references and `DownloadUrl`; never include file bytes, storage keys or storage URLs. Notifications alone registers `DocumentEmailRequestedEventHandler` and sends through SMTP.

1. The owner authorizes delivery and supplies an absolute HTTP(S) `DownloadUrl` to its **login-protected owner endpoint**. That endpoint must authorize the caller before reading the document. Other URI schemes are rejected. Do not use signed email links or temporary object-storage URLs.
2. Notifications optionally resolves the read-only `IFileAccess` Shared port. Files is not required: without `--include-pdf` or an `IFileAccess` registration, the email is link-only.
3. All referenced files must be Ready and fit the **combined** `SmtpSettings:AttachmentMaxBytes` limit. Its default is **5 MB = 5_242_880 bytes**; configuration must be positive. Exactly the limit is allowed. Stream reads are capped independently of metadata.
4. If any file is missing, not Ready, oversized or unreadable, Notifications discards all attachments and sends the link-only email instead. It never sends a partial attachment set or fails the event merely for a file problem. File contents, filenames, links and provider exception text must not enter logs.

The `document-delivery` template uses `DocumentDeliveryModel` and the same `.txt.liquid` + MJML/compiled `.html.liquid` pipeline as other emails. Both bodies retain the owner link, including when files are attached.

Filenames are sanitized **when the MIME message is built**: `/`, `\\` and control characters are removed, leading dots are trimmed, empty names become `attachment`, and names are limited to 100 characters. `EmailMessage` at the sender boundary still carries the original display name.

Integration coverage inserts the event into a module's Outbox and polls the real `ProcessOutboxMessagesJob` path with an isolated `IFileAccess` fake:

- Ready small PDF: exactly one captured `EmailMessage`, exact attachment bytes and original filename.
- Metadata above a configured threshold: exactly one link-only email, with the owner URL in the text and no file-stream read.

`MimeMessageFactoryTests` separately covers MIME structure and filename sanitization; `FakeEmailSender` replaces MIME construction and SMTP in integration tests.

## Previewing and reviewing emails locally

Mailpit is a dev-only mail catcher (`axllent/mailpit`, tag pinned in `docker-compose.yml` and `src/AppHost/Program.cs`). SMTP listens on `localhost:1025` and the inbox UI on <http://localhost:8025>. Under Aspire, `AppHost` starts it and points the API at it. With `docker compose up -d` and `ASPNETCORE_ENVIRONMENT=Docker`, `appsettings.Docker.json` does the same (`EnableSsl` is `false` because Mailpit has no TLS). `docker-compose.full.yml` does not include it; it is a production-like stack.

Before merging a change to a template:

1. Trigger the email (for example register a user) and open it in Mailpit.
2. Open the **HTML Check** tab and confirm there are no critical (unsupported) findings for the constructs the template uses.
3. Check the HTML, HTML source and Text tabs: the plain-text part must carry the same link as the button.
4. Manual client review, for each changed template:
   - [ ] Gmail (web): layout, button, link target, no clipped content.
   - [ ] Outlook (desktop): layout, button padding (MSO fallback), fonts, images off.
   - [ ] Dark mode: text remains readable.
   - [ ] Long and accented names (for example `Julián Muñoz-Hernández`) do not break the layout.

Mailpit is never a production dependency; production uses the configured SMTP provider.

## Tests

- Unit: renderer behavior, MIME structure, header validation, snapshots, link integrity, escaping, and template completeness.
- Integration: `FakeEmailSender.Messages` captures complete `EmailMessage` values, including attachments; its existing `SentEmails` view retains recipient, subject and both bodies. Poll for side effects as described in [testing](testing.md).
