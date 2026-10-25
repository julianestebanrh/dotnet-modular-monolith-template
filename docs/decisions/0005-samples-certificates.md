# Demonstrate cross-module document delivery in an optional owner sample

**Status:** Accepted

## Context

The Example module demonstrates application patterns, but does not provide a complete reference for an owner requesting a PDF from Files, authorizing its download and asking Notifications to deliver it. Putting that business workflow in Files would mix generation infrastructure with owner data and authorization; making Notifications depend on Files or the owner would violate module boundaries.

The Files/PDF and document-email capabilities already exist independently. The sample must demonstrate their composition without making every generated project carry sample business code, changing Example, or adding direct module-to-module references.

## Decision

- Add the Certificates owner module behind `--include-sample` (default false). It requires `--include-pdf true`; when PDF is absent, ignore `--include-sample`. The computed `SampleEnabled = IncludeSample && IncludePdf` gates wiring and shared-document references; source exclusions remove sample code, tests, the feature guide and this ADR. Example remains independent.
- Certificates owns its aggregate, `certificates` schema, `CertificatesModuleDbContext`, migration and Outbox participation. Obtain the user id and requester email from `ICurrentUser`; store the creation snapshot and mutate Requested/Ready/Failed state only through aggregate methods.
- Save `FileGenerationRequestedEvent` in the owner's Outbox with creation. Use owner `certificates`, type `certificate`, template `certificate` (version 1) and stable idempotency key `certificate:{id}`. Requests carry references only. The owner registers its template, read-only model provider and explicit model type; Files does not reference its assembly or read its schema.
- Files performs durable rendering/storage through its existing Outbox-to-Hangfire pipeline. On `FileReadyEvent`, Certificates atomically marks the certificate Ready and writes `DocumentEmailRequestedEvent` in its own Outbox. On terminal `FileGenerationFailedEvent`, it marks Failed without requesting email. Stable Inbox keys and business-state checks make repeated/foreign completion a no-op.
- Only Notifications consumes document-email requests and injects `IEmailSender`. It resolves file metadata/bytes through Shared `IFileAccess`, never a Files assembly reference. Attach the PDF when Ready/readable and combined size is at most `SmtpSettings:AttachmentMaxBytes` (default `5_242_880` bytes); otherwise send the owner link only. Keep the existing Liquid/MJML rendering and safe-degradation rules.
- Require authentication for creation, status and download. The owner returns NotFound for foreign/unknown certificates and checks ownership before `IFileAccess.OpenReadAsync`. Email links point to the login-protected owner endpoint, not storage, a public Files route or a signed authorization bypass.
- Keep integration tests that run the real owner/Outbox/Files/Notifications path with a fake PDF renderer, assert attachment and authorized download bytes, reject foreign/anonymous access, and cover repeated completion and failure. Preserve module-boundary tests; a successful build alone does not prove delivery or authorization.

## Consequences

- Projects can keep Files without Certificates, and can keep Certificates without Example. Projects without PDF never receive a dangling sample module or documentation reference.
- Adopters have a working owner reference rather than needing to infer transactional boundaries from infrastructure-only tests. They must still choose their own business model, snapshot/revision semantics, idempotency keys, retention and authorization policy.
- Generation and email are asynchronous and independently observable. Ready means the PDF completed, not that SMTP delivery succeeded. Outbox/Inbox and state checks do not provide exactly-once SMTP delivery.
- The sample stores recipient data and a requester-email snapshot in its own schema. Removing deployed code requires a deliberate data/queued-work plan and forward-only migration discipline, not deletion of migration history.
- A large or temporarily unreadable PDF can produce a link-only email. Download remains available only to its authenticated owner; possession of the email does not grant access.
- The sample does not add editing, list/delete, regeneration or automatic recovery endpoints. Owners must design those capabilities rather than treating a reference module as a complete certificate product.

## Evidence

- [Certificates guide](../development/samples-certificates.md), [Files/PDF decision](0004-files-module-and-pdf-generation.md), [module communication](../architecture/module-communication.md)
- [Module registration](../../src/Modules/Certificates/CertificatesModule.cs), [aggregate](../../src/Modules/Certificates/Domain/Certificate.cs), [context](../../src/Modules/Certificates/Infrastructure/Persistence/CertificatesModuleDbContext.cs)
- [Create request](../../src/Modules/Certificates/Features/CreateCertificate/CreateCertificateCommandHandler.cs), [model provider](../../src/Modules/Certificates/Pdf/CertificatePdfModelProvider.cs), [template](../../src/Modules/Certificates/Pdf/CertificatePdfTemplate.cs)
- [Ready handler](../../src/Modules/Certificates/EventHandlers/FileReadyEventHandler.cs), [failure handler](../../src/Modules/Certificates/EventHandlers/FileGenerationFailedEventHandler.cs), [authorized download](../../src/Modules/Certificates/Features/DownloadCertificate/DownloadCertificateQueryHandler.cs)
- [Document-email contract](../../src/Shared/Contracts/Events/DocumentEmailRequestedEvent.cs), [Notifications consumer](../../src/Modules/Notifications/EventHandlers/DocumentEmailRequestedEventHandler.cs), [attachment policy](../development/email-templates.md#document-emails-with-attachments)
- [Unit tests](../../tests/UnitTests/Certificates/), [endpoint tests](../../tests/IntegrationTests/Certificates/CertificateEndpointsTests.cs), [full delivery pipeline](../../tests/IntegrationTests/Certificates/CertificateDeliveryTests.cs), [Certificates boundaries](../../tests/ArchitectureTests/CertificatesModuleTests.cs), [Files boundaries](../../tests/ArchitectureTests/FilesModuleTests.cs)
- Source-template gating in `.template.config/template.json` and CLI flag mapping in `.template.config/dotnetcli.host.json` (template metadata is not copied into generated projects)
