# Certificates: an optional cross-module sample

Certificates demonstrates a complete owner-module workflow: request a PDF, receive completion, authorize its download and ask Notifications to email it. Copy the ownership and transactional boundaries, not the sample's business vocabulary. The existing Example module remains an independent reference for simpler application patterns.

## Enable and try it

```bash
dotnet new modular-monolith -n MyProject --include-pdf true --include-sample true
```

Both flags default to false. `--include-sample` is **ignored without `--include-pdf`**: the computed template symbol `SampleEnabled` is `IncludeSample && IncludePdf`. Certificates is independent of `--ExampleModule`; `--ExampleModule false --include-pdf true --include-sample true` keeps this sample without Example.

1. Configure and start Files' dependencies as described in [Files and PDF](files-and-pdf.md#configuration-and-startup): storage, internal Gotenberg, PostgreSQL and Redis. Aspire or Compose provides the local infrastructure. Configure SMTP or use local Mailpit to inspect the email.
2. Authenticate, then send `POST /api/v1/certificates` with JSON such as `{"recipientName":"Ada Lovelace","title":"Achievement"}`. Ownership and the requester email come from `ICurrentUser`, not the request body. The response is `201 Created` with `certificateId` and a status-resource Location.
3. Poll `GET /api/v1/certificates/{id}` until `status` is Ready or Failed. Generation is asynchronous; a successful POST does not mean the PDF or email is ready.
4. Once Ready, download through `GET /api/v1/certificates/{id}/download` as the same authenticated user. Notifications delivers the PDF attachment or a login-protected link as described below.

Use the [email guide](email-templates.md#document-emails-with-attachments) for SMTP and attachment behavior. The sample adds no public Files endpoint and no signed email download link.

## End-to-end flow

```mermaid
sequenceDiagram
    actor User as Authenticated owner
    participant C as Certificates
    participant CO as Certificates Outbox
    participant F as Files pipeline
    participant FO as Files Outbox
    participant N as Notifications
    User->>C: POST /api/v1/certificates
    C->>CO: Requested certificate + files.generation-requested (one transaction)
    C-->>User: 201 Created + certificateId
    CO->>F: Dispatch FileGenerationRequestedEvent through Inbox
    F->>F: Persist/reuse Pending metadata; enqueue file id in Hangfire
    F->>C: Read-only CertificatePdfModelProvider lookup through Shared port
    C-->>F: Creation snapshot (name, title, issue date)
    F->>F: Claim, render owner template with Gotenberg, store PDF
    F->>FO: Ready + files.file-ready (one transaction)
    FO->>C: Dispatch FileReadyEvent through Inbox
    C->>CO: Mark Ready + notifications.document-email-requested (one transaction)
    CO->>N: Dispatch DocumentEmailRequestedEvent through Inbox
    N->>F: Read metadata/bytes through Shared IFileAccess
    alt Ready and readable PDF, total bytes <= SmtpSettings:AttachmentMaxBytes
        N-->>User: SMTP email with certificate.pdf attachment and owner link
    else Missing, not Ready, oversized or unreadable file
        N-->>User: SMTP email with login-protected owner link only
    end
    User->>C: Authenticated GET /api/v1/certificates/{id}/download
    C->>C: Check caller owns certificate and status is Ready
    C->>F: IFileAccess.OpenReadAsync("certificates", fileId)
    F-->>C: PDF stream
    C-->>User: application/pdf attachment
```

### Transactions, state and retries

- Certificates owns the `certificates` schema, `CertificatesModuleDbContext` and its Outbox. Creating a certificate saves `FileGenerationRequestedEvent` with `OwnerModule = "certificates"`, `OwnerType = "certificate"`, `OwnerId = certificate id`, `TemplateKey = "certificate"` and stable `IdempotencyKey = certificate:{id}` in the same save. The event contains references, not the recipient model or HTML.
- The owner registers `CertificatePdfTemplate` (key `certificate`, version `1`, no external assets), `CertificatePdfModelProvider` and explicit `AddTemplateModel<CertificateModel>()`. Background lookup checks owner type, id and idempotency key and reads the stored creation snapshot without an HTTP caller. Files never references the Certificates assembly or schema.
- Files owns claims, rendering, storage and completion events. Its lightweight request handler enqueues only a file id; the heavy job stays outside Outbox dispatch. See [Files state and retry rules](files-and-pdf.md#state-idempotency-and-retries).
- Certificates' Ready handler accepts only its owner/type references and a Requested certificate, marks it Ready with `FileId`, then saves `DocumentEmailRequestedEvent` in that same transaction. The failure handler marks a Requested certificate Failed on `files.generation-failed`; no document email is queued. Repeated or foreign completion events do not change the certificate or queue a second email.
- Inbox keys are stable (`certificates.file-ready.handler` and `certificates.file-generation-failed.handler`). Delivery remains at-least-once: business idempotency prevents a repeated completion from enqueueing another email, and the `xmin` concurrency token on `Certificate` makes concurrent deliveries of the same completion mutually exclusive: the loser commits nothing and is treated as already handled (`CertificateConcurrencyTests`), but SMTP delivery itself is not an exactly-once guarantee.

### Attachment versus link

Notifications alone consumes `DocumentEmailRequestedEvent` (`notifications.document-email-requested`). The event carries recipient/message details, file-id/display-name references and the owner download URL; never bytes, storage keys or storage URLs. Certificates does not inject `IEmailSender` or reference Notifications.

`SmtpSettings:AttachmentMaxBytes` is a positive **combined** attachment limit, default `5_242_880` bytes (5 MB). Equality is allowed. For this sample's one PDF, a Ready, readable file at or below the limit is attached as `certificate.pdf`. If it exceeds the limit, is missing/not Ready or cannot be read, Notifications sends the link-only email instead. Notifications can also operate without Files registered; that general workflow falls back to the link. Email bodies use the existing `document-delivery` Liquid/MJML templates.

The link is `AppSettings:BaseUrl` plus `/api/v1/certificates/{id}/download`. It must be absolute HTTP(S) and points to the owner endpoint, **requires login as the owner**, and is not a bearer credential that bypasses authorization. Do not log recipient models, rendered HTML, file contents, download links or exception text.

## Endpoints and authorization

Endpoint routes are relative in code; the host supplies `/api/v1`.

| Method and route | Result and authorization |
|---|---|
| `POST /api/v1/certificates` | Authenticated caller only. Body: `recipientName` and `title` (required, at most 200 characters each). Returns `201` with `certificateId`; invalid input returns `400`. No caller-selected user id or email. |
| `GET /api/v1/certificates/{id}` | Owner only; returns `200` with `certificateId`, `status`, `title`, `recipientName` and `createdAt`. The storage file id is not exposed. Unknown ids and another user's certificate both return `404`. |
| `GET /api/v1/certificates/{id}/download` | Owner check occurs **before** `IFileAccess`. Ready returns `200`, `application/pdf`, `Content-Disposition: attachment; filename="certificate.pdf"`. Unknown/foreign ids return `404`; Requested/Failed returns `409`; a file-read failure returns a generic `500` without storage details. |

All three endpoints return `401` for anonymous callers. Email possession grants no additional download access. There is no update, delete, retry or public download endpoint in the sample.

## Build your own owner module

Use [`src/Modules/Certificates`](../../src/Modules/Certificates/) as the working reference and [module communication](../architecture/module-communication.md) as the boundary contract.

| Copy the pattern | Adapt deliberately |
|---|---|
| Aggregate, own schema/context, configuration and migration | Replace the Certificate vocabulary and state transitions. Keep mutation in aggregate methods, DI interceptor wiring, Npgsql retries and `IOutboxContext` registration. |
| Command/queries and authenticated endpoints | Obtain identity from `ICurrentUser`; authorize status/download in the owner. Never accept an arbitrary owner module name or user id from callers. |
| Request event in the owner's transaction | Choose unique owner/type/template keys and a stable document/revision idempotency key. Do not call Files directly or enqueue after the business save. |
| Template/model/provider and both provider DI registrations | Register `IPdfTemplate`, generic and non-generic `IPdfModelProvider` for the same scoped provider, and `AddTemplateModel<T>()`. Choose snapshot versus live data and scope background lookup by trusted references. |
| Ready/failure handlers with stable unique Inbox keys | Filter owner/type, make repeated completion a no-op, persist owner state and any follow-up Contracts event atomically. Register handlers only in their owning module. |
| Document email and owner download | Emit `DocumentEmailRequestedEvent` with file references and an absolute login-protected owner URL. Only Notifications composes/sends email; only the owner authorizes downloads. |
| Host wiring and tests | Add module registration, module project references in the host/solution/tests, startup migrations, boundary tests, fake-renderer integration coverage and unique test identities. |

Do not copy cross-module assembly references: Certificates has none to Files, Notifications or Identity. Use Shared Contracts for writes/side effects and Shared Application ports for reads. See [ADR 0005](../decisions/0005-samples-certificates.md) for the rationale.

## Remove the sample

**Before generation:** omit `--include-sample` (or pass `--include-sample false`). Keep `--include-pdf true` if you want Files for your own modules. Sample source, tests, this guide and ADR 0005 are excluded automatically; Files and Notifications remain independent.

**From an already generated project:**

1. Remove Certificates registration/usings, endpoint assembly scanning (via its registration), and the Certificates startup-migration entry from `src/Api/Program.cs`.
2. Remove its module project and project references from the solution, API and test projects. Remove the Certificates source and feature-specific unit/integration/architecture tests. Remove Certificates entries from shared test assembly/context lists, fixture migration setup and test-host wiring as well.
3. Remove this guide, ADR 0005 and their entries in the documentation map, decision index, root README and AGENTS contract. Retain general Files and document-email documentation and contracts when other owners use them.
4. Run the build and all three test suites. Keep Files' storage/rendering configuration if another owner uses PDF generation; removing Certificates does not remove Files or Gotenberg.

If the module has been deployed, stop new requests, drain or deliberately resolve its queued work, and plan a separate retention/data-removal change. Do not rewrite shipped migration history, delete shared Outbox/Inbox data indiscriminately or drop its schema as a source-code cleanup shortcut.

## Verification references

- [Aggregate and handler unit tests](../../tests/UnitTests/Certificates/)
- [Endpoint and ownership integration tests](../../tests/IntegrationTests/Certificates/CertificateEndpointsTests.cs)
- [Full delivery pipeline](../../tests/IntegrationTests/Certificates/CertificateDeliveryTests.cs): fake `IPdfRenderer`, real Outbox/Files/storage/Notifications flow, exact attachment/download bytes, duplicate completion, failure and authorization.
- [Certificates module boundaries](../../tests/ArchitectureTests/CertificatesModuleTests.cs) and [Files boundaries](../../tests/ArchitectureTests/FilesModuleTests.cs): no direct module dependencies in either direction.
