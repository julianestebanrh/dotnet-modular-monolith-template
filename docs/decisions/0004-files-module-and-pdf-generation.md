# Keep file generation optional, owner-defined and reference-only

**Status:** Accepted

## Context

Some generated projects need durable PDF generation; others should not carry a Files module or browser-rendering dependency. Business modules must retain their own templates, data and authorization without Files referencing their assemblies. Rendering is too heavy for an Outbox dispatch handler, and retries must not put model data or exception payloads into durable job arguments or logs.

HTML-to-PDF must support uploaded CSS, fonts, images and Unicode without granting Chromium network access. The selected engine is Gotenberg rather than embedding Playwright or PuppeteerSharp in the application process, or adopting IronPDF. QuestPDF is not used, as an explicit user constraint. This is a dependency and isolation choice, not a claim that those alternatives lack rendering capabilities.

## Decision

- Gate the Files module, shared access/rendering ports, Contracts events, service wiring, infrastructure and feature-specific tests behind `--include-pdf` (default false). Exclude this ADR and the [feature guide](../development/files-and-pdf.md) from projects generated without the flag; gate references from shared documentation too. General byte storage remains independent.
- Files owns `FileRecord`, the `files` PostgreSQL schema and `FilesModuleDbContext`. It participates through `IOutboxContext`, uses the DI-resolved domain-event interceptor and Npgsql retries, and has a module-owned migration. Other modules use Shared ports and Contracts, never Files' assembly or tables.
- Owners register `IPdfTemplate`, `IPdfModelProvider<TModel>` and explicit Fluid model registrations. The request carries only owner/template references and a stable idempotency key. PII-bearing model values and HTML stay out of the Outbox and Hangfire arguments. Providers authorize and scope their read-only lookups; owners choose snapshot versus live data.
- Persist the request in the owner's Outbox with its business change. Files' lightweight handler creates/reuses Pending metadata and enqueues only the file id. Hangfire performs model lookup, Fluid rendering, Gotenberg conversion and storage. Ready/terminal-failure state and completion events commit together through Files' Outbox. This follows the [Outbox plus Hangfire decision guide](../architecture/outbox-vs-hangfire.md), rather than a post-business-save enqueue that could lose the request.
- Enforce uniqueness on `(OwnerModule, IdempotencyKey)`. Use PostgreSQL `xmin` for competing claims/completions and a bounded Processing lease for abandoned work. Reuse a Ready object only when the configured provider matches and the object exists. Retries and recovery remain idempotent, not exactly once; lease expiry needs a later execution, not an automatic sweep.
- Render through `IPdfRenderer`, implemented internally by the typed `GotenbergPdfRenderer` client. Upload `index.html` and assets as multipart files. Keep Chromium flags `--chromium-deny-public-ips=true --chromium-deny-private-ips=true --chromium-disable-javascript=true`; the service also uses `--api-timeout=60s`. Gotenberg stays internal only; Compose binds its port to loopback.
- The API host opts both rendering and health clients out of ServiceDefaults resilience with `RemoveAllResilienceHandlers()`. Rendering owns its bounded deadline; the generation job owns retries, so HTTP POSTs must not retry implicitly or inherit the global 10-second attempt timeout.
- Pin `gotenberg/gotenberg:8.38.1-chromium` by digest `sha256:5da4ab7b8fe7326537369e17b661be765d9a2887f77722faacdbe6d55812fb96` in Compose, Aspire, tests and CI pre-pulls. Upgrade the pin together with the Gotenberg contract-suite verification.
- Keep downloads owner-authorized through `IFileAccess`; there is no public Files download endpoint. Local storage returns no temporary URL, so the owner streams instead. Persist and emit only whitelisted failure messages; do not log HTML, model values or exception text.

## Consequences

- Projects without the flag retain general storage without Files or Gotenberg. Projects with it must configure `Storage:Provider` and `Pdf:Gotenberg:BaseUrl`; startup fails clearly when either is missing.
- No model serialization is needed in durable messages, but owners must design authorized background lookups and revision/snapshot semantics. The template version is selected at execution, not pinned in the request.
- The heavy step no longer blocks Outbox delivery. A crash around enqueue can still duplicate jobs; persisted claims, deterministic storage keys and owner idempotency are required.
- Three classified generation attempts and whitelisted failures bound ordinary retries. Operators must distinguish a retryable Failed record from terminal completion and inspect Hangfire for stuck jobs; the lease is not a recovery scheduler.
- Browser conversion adds a separately operated internal service. Secure flags and contract tests are upgrade obligations; URL syntax validation does not establish network isolation.
- PDF responses and S3 uploads are buffered in memory, with 25 MB defaults. Higher limits require a concurrency/memory budget. No sample business module or email-attachment workflow is included.

## Evidence

- [Files and PDF guide](../development/files-and-pdf.md)
- [Files module registration](../../src/Modules/Files/FilesModule.cs), [aggregate](../../src/Modules/Files/Domain/FileRecord.cs), [mapping and xmin](../../src/Modules/Files/Infrastructure/Persistence/Configurations/FileRecordConfiguration.cs)
- [Request handler](../../src/Modules/Files/EventHandlers/FileGenerationRequestedEventHandler.cs), [generation job](../../src/Modules/Files/Jobs/GenerateFileJob.cs), [failure/retry policy](../../src/Modules/Files/Jobs/GenerationFailure.cs)
- [Model-provider contract](../../src/Shared/Application/Ports/IPdfModelProvider.cs), [request event](../../src/Shared/Contracts/Events/FileGenerationRequestedEvent.cs), [read port](../../src/Shared/Application/Ports/IFileAccess.cs)
- [Gotenberg renderer](../../src/Shared/Infrastructure/Pdf/GotenbergPdfRenderer.cs), [registration](../../src/Shared/Infrastructure/Extensions/PdfServiceExtensions.cs), [host resilience opt-out](../../src/Api/Infrastructure/SharedInfrastructureExtensions.cs)
- [Compose](../../docker-compose.yml), [Aspire](../../src/AppHost/Program.cs); source-template gating in `.template.config/template.json` and CLI flag mapping in `.template.config/dotnetcli.host.json` (template metadata is not copied into generated projects)
- [Pipeline and test owner](../../tests/IntegrationTests/Files/GenerationPipelineTests.cs), [persistence tests](../../tests/IntegrationTests/Files/FilePersistenceTests.cs), [Gotenberg contract tests](../../tests/IntegrationTests/Pdf/GotenbergContractTests.cs), [renderer tests](../../tests/UnitTests/Pdf/PdfRendererTests.cs), [architecture tests](../../tests/ArchitectureTests/FilesModuleTests.cs)
