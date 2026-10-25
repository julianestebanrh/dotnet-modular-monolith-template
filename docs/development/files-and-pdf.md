# Files and PDF Generation

Only available when the project is generated with `--include-pdf`.

Use Files when an owner module needs a durable, asynchronously generated PDF with metadata and an authorized download path. Files owns generation and storage references; the owner owns business data, templates, model lookup and authorization. For byte storage without this workflow, use [file storage](file-storage.md) instead.

## Quick path

1. Register an owner-defined `IPdfTemplate`, `IPdfModelProvider<TModel>` and `AddTemplateModel<TModel>()`.
2. Save `FileGenerationRequestedEvent` in the **owner's Outbox**, in the transaction that changes its business state. Use a stable idempotency key.
3. Consume `FileReadyEvent` and `FileGenerationFailedEvent` in the owner through idempotent `IEventHandler<T>` implementations with unique `[InboxHandlerKey]` values.
4. Authorize the caller in the owner before reading through `IFileAccess`. Files has no public download endpoint.

## End-to-end flow

```mermaid
sequenceDiagram
    participant Owner as Owner module
    participant OO as Owner Outbox
    participant Files as Files request handler
    participant Job as Hangfire / GenerateFileJob
    participant Provider as Owner model provider
    participant Renderer as Fluid / Gotenberg
    participant Storage as IFileStorage
    participant FO as Files Outbox
    Owner->>OO: Business state + FileGenerationRequestedEvent (one transaction)
    OO->>Files: Dispatch references through Inbox
    Files->>Files: Create or reuse Pending FileRecord
    Files->>Job: Enqueue file id only
    Job->>Job: Claim Processing with xmin + lease
    Job->>Provider: GetModelAsync(owner references)
    Provider-->>Job: Authorized, scoped model
    Job->>Renderer: Fluid HTML, then uploaded HTML + assets to Gotenberg
    Renderer-->>Job: PDF stream
    Job->>Storage: Save PDF
    Job->>FO: Ready state + FileReadyEvent (one transaction)
    Note over Job,FO: Permanent or exhausted failure: Failed + FileGenerationFailedEvent
    FO->>Owner: Dispatch completion through Inbox
```

The request handler does no rendering or storage I/O. Its insert and Hangfire enqueue are separate operations: a crash before the Inbox mark can enqueue twice, so the job's persisted claim is authoritative. See [Outbox vs Hangfire](../architecture/outbox-vs-hangfire.md) for the two responsibilities.

## Minimal owner example

The following is the successful owner shape from [`GenerationPipelineTests`](../../tests/IntegrationTests/Files/GenerationPipelineTests.cs): `tests.owner`, `document`, `tests.pdf`, version `7`, `OwnerModel`, uploaded `style.css`, and the typed provider bridge. Fault injection and the test's private-data probe are omitted. This is a wiring example, not a production authorization implementation: the fixture provider returns constant data and the receiver collects events in memory.

### Template and model provider

Place these in the **owning module**, not Files or Shared. `IPdfTemplate` is non-generic; `ModelType` identifies its model.

```csharp
using System.Text;
using ErrorOr;
using ModularMonolith.Shared.Application.Ports;

public sealed record OwnerModel(string Text);

public sealed class OwnerTemplate : IPdfTemplate
{
    public string OwnerModule => "tests.owner";
    public string Key => "tests.pdf";
    public int Version => 7;
    public string HtmlSource =>
        "<html><head><meta charset='utf-8'><link rel='stylesheet' href='style.css'></head><body>Julián 山田 {{ Model.Text }}</body></html>";
    public IReadOnlyList<PdfAsset> Assets =>
        [new("style.css", Encoding.UTF8.GetBytes("body { color: #123456; }"))];
    public PdfPageOptions? Page => null;
    public Type ModelType => typeof(OwnerModel);
}

public sealed class OwnerProvider : IPdfModelProvider<OwnerModel>
{
    public string TemplateKey => "tests.pdf";

    public Task<ErrorOr<OwnerModel>> GetModelAsync(PdfModelRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Test-only constant model. Replace with an authorized, owner-scoped lookup.
        return Task.FromResult<ErrorOr<OwnerModel>>(new OwnerModel("Reference document"));
    }
}
```

Production providers **must authorize and scope every lookup** using `OwnerType`, `OwnerId` and `IdempotencyKey`. They run in a background scope, not the initiating HTTP request; do not assume a current caller is available. Decide whether the references select an immutable snapshot or live data. Keep the lookup read-only and idempotent, propagate cancellation, and never log model values. Returning an `ErrorOr` error produces the public model-unavailable failure, not the provider's error description.

Register in the owner's module registration method (with `Microsoft.Extensions.DependencyInjection` and `ModularMonolith.Shared.Infrastructure.Extensions`):

```csharp
services.AddSingleton<IPdfTemplate, OwnerTemplate>();
services.AddScoped<OwnerProvider>();
services.AddScoped<IPdfModelProvider<OwnerModel>>(sp => sp.GetRequiredService<OwnerProvider>());
services.AddScoped<IPdfModelProvider>(sp => sp.GetRequiredService<OwnerProvider>());
services.AddTemplateModel<OwnerModel>();
```

Both provider registrations point at the same scoped instance; the non-generic registration is what Files dispatches. Use unique template/provider keys across the application. Files checks that the template belongs to the requested `OwnerModule`, that the model's runtime type exactly matches `ModelType`, and that `Version` is positive. Nested model types need their own `AddTemplateModel<T>()`. Liquid uses `{{ Model.Text }}` with HTML escaping; do not mark values safe/raw. See [email templates](email-templates.md) for the shared renderer's registration and bounded-execution rules.

### Emit the request from the owner's transaction

In the owner's persistence code, `ownerDb` below is **that owner's context**, exposed here as `IOutboxContext` (`ModularMonolith.Shared.Infrastructure.Outbox`); `clock` is the injected `TimeProvider`, `ownerId` is an opaque authorized identifier, and `ct` is the operation's cancellation token. Do not resolve an arbitrary `IOutboxContext` or use Files' context. Save the business change and event together:

```csharp
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

// Stable for this document/version; do not generate a new key on each delivery.
var request = new FileGenerationRequestedEvent(
    "tests.owner", "document", ownerId, "tests.pdf", $"document:{ownerId}:7");
ownerDb.Enqueue(request, clock.GetUtcNow().UtcDateTime);
await ownerDb.SaveChangesAsync(ct);
```

Keep references opaque and free of PII. No model, HTML, asset bytes, storage key or temporary URL goes into the event. The test harness emits through Files' context only to exercise dispatch without introducing a real business module; that harness shortcut is not the owner integration pattern.

### Receive completion in the owner

This adapts the test's `ReadyReceiver` collection pattern to both results. It is copy-pasteable for observing the wiring; replace the in-memory dictionaries with the owner's persisted, idempotent business updates before production. Filter by owner because every registered handler receives the event, and persist your changes before returning. Do not add module-to-module assembly references.

```csharp
using System.Collections.Concurrent;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

[InboxHandlerKey("tests.files-ready.handler")]
public sealed class ReadyReceiver : IEventHandler<FileReadyEvent>
{
    private readonly ConcurrentDictionary<Guid, FileReadyEvent> _events = new();
    public IEnumerable<FileReadyEvent> Events => _events.Values;
    public Task HandleAsync(FileReadyEvent domainEvent, CancellationToken ct)
    {
        if (domainEvent.OwnerModule == "tests.owner")
            _events.TryAdd(domainEvent.FileId, domainEvent);
        return Task.CompletedTask;
    }
}

[InboxHandlerKey("tests.files-failed.handler")]
public sealed class FailedReceiver : IEventHandler<FileGenerationFailedEvent>
{
    private readonly ConcurrentDictionary<Guid, FileGenerationFailedEvent> _events = new();
    public IEnumerable<FileGenerationFailedEvent> Events => _events.Values;
    public Task HandleAsync(FileGenerationFailedEvent domainEvent, CancellationToken ct)
    {
        if (domainEvent.OwnerModule == "tests.owner")
            _events.TryAdd(domainEvent.FileId, domainEvent);
        return Task.CompletedTask;
    }
}
```

For this in-memory demonstration register singleton receivers so their observations survive dispatch scopes:

```csharp
services.AddSingleton<IEventHandler<FileReadyEvent>, ReadyReceiver>();
services.AddSingleton<IEventHandler<FileGenerationFailedEvent>, FailedReceiver>();
```

Production handlers normally use the owner's scoped registration/scanning convention and persistence. Register each handler only once. `[InboxHandlerKey]` values must stay stable and unique. Inbox deduplication is not exactly-once delivery; repeated completion after regeneration must also be safe.

## Downloads: authorize first

The owner decides whether the user may access the business document **before** invoking the scoped `IFileAccess` port. Pass the owner module name from code, never from untrusted input. Its case-sensitive owner check is an extra boundary, not user authorization.

| Operation | Result and responsibility |
|---|---|
| `GetMetadataAsync` / `FindByIdempotencyKeyAsync` | Public status and metadata snapshot; no storage provider/key or `SafeError`. A snapshot does not guarantee a later read. |
| `OpenReadAsync` | Ready-only stream; the caller owns and disposes it. |
| `GetTemporaryUrlAsync` | Ready-only URL for an existing object; lifetime must be positive and at most seven days. Treat it as a bearer credential and never log it. |
| Successful URL result with `null` | `Local` cannot sign URLs: fall back to `OpenReadAsync` through the owner. |
| Missing file or wrong owner | `files.not_found`: `File not found.` |
| Pending, Processing or Failed download | `files.not_ready`: `File is not ready.` |
| Missing object, provider mismatch or storage failure | `files.storage_unavailable`: `File storage is unavailable.` |

Reads do not regenerate or change status. `IFileStorage` is one configured backend, not a provider router; changing `Storage:Provider` does not migrate old objects.

## State, idempotency and retries

`FileRecord` stores owner references, idempotency key, template identity, storage metadata, SHA-256, status, a whitelisted `SafeError`, and audit timestamps. State changes go through aggregate methods; timestamps are persisted during save.

| From | Operation / condition | To / effect |
|---|---|---|
| New request | `Request` | Pending; template version is unknown until successful generation. |
| Pending or Failed | `StartProcessing` | Processing; clear the previous error. |
| Processing | Another execution before lease expiry | No work; keep the existing claim and schedule one recovery run for when the lease expires. |
| Processing | `StartProcessing` at or after lease expiry | Processing with a new claim time. |
| Processing | `RecordTemplateVersion` + `MarkReady` | Ready with provider, opaque key, content type, size and SHA-256; commit `FileReadyEvent` in the same transaction. |
| Processing | `MarkFailed` | Failed with a safe message; terminal failures commit `FileGenerationFailedEvent` in the same transaction. |
| Ready | Current provider matches and object exists | Reuse without rendering, storage write or another completion event. |
| Ready | Object missing or provider changed | `Regenerate` claims Processing and clears storage metadata; regenerate using the current configuration. |

- `(OwnerModule, IdempotencyKey)` is unique. Duplicate requests reuse the first record, even if later references differ; use a new stable key for a genuinely different document or revision. The handler enqueues only Pending or Failed records.
- PostgreSQL `xmin` arbitrates competing claims and completions. Claim persistence happens **before** model lookup, render or storage. A lost concurrency race does not retry the losing completion.
- The lease defaults to 10 minutes. Set it longer than expected model/render/storage time; it is not renewed during execution. Shutdown cancellation leaves Processing for a later execution to reclaim after expiry. There is no periodic lease-expiry sweep: recovery is scheduled by the execution that finds a live claim (it schedules one run for the expiry time), so a Hangfire retry that arrives early is never silently consumed. Every attempt writes its own immutable object key (`files/{fileId}/{attempt}.pdf`); only the attempt that wins the `xmin` completion keeps its object, and a losing or failed attempt deletes the object it uploaded.
- The job explicitly declares `[AutomaticRetry(Attempts = 3, OnAttemptsExceeded = AttemptsExceededAction.Fail)]`. Classified transient generation failures use **three total attempts**: initial execution (`RetryCount = 0`), retry 1, and terminal retry 2 (`RetryCount >= 2`). Earlier failures release the claim to Failed and throw only a safe retry exception; the final classified failure emits an event and returns. Hangfire's attribute permits three retries for exceptions that escape outside that classified path; do not interpret it as four model/render/storage attempts for an ordinary classified failure.
- A Failed status alone does not mean retries are exhausted. Permanent failures emit immediately; transient failures emit only on the final classified attempt. Inspect Hangfire and the completion event together. An approved replay can process Failed again; terminal failure is not an immutable tombstone.
- A failed Ready-object existence probe is classified, not treated as proof of absence; it does not immediately render over an unavailable backend.

### Failure classification and public messages

Only these messages may be stored in `SafeError` or sent as the failure event's `Reason`. No exception payload crosses this boundary.

| Cause | Policy | Public message |
|---|---|---|
| Unknown template or wrong template owner | Permanent | `File template not found.` |
| Missing provider or provider returns errors | Permanent | `File model unavailable.` |
| Fluid failure, wrong model type or invalid template version | Permanent | `File template failed.` |
| Invalid render request, rejected response (including 4xx), wrong media type or invalid PDF signature | Permanent | `File render rejected.` |
| Request/PDF size cap | Permanent | `File generation failed.` |
| Storage size cap | Permanent | `File storage failed.` |
| Other `FileStorageException` categories | Transient | `File storage failed.` |
| Render deadline | Transient | `File generation timed out.` |
| Renderer network/I/O failure or 5xx | Transient | `PDF service unavailable.` |
| Unexpected exception | Transient | `File generation failed.` |

## Configuration and startup

| Key | Default / requirement |
|---|---|
| `Pdf:Gotenberg:BaseUrl` | Required with Files; internal absolute HTTP(S), no credentials, query or fragment. Development and Docker profiles use `http://localhost:3000`; Aspire supplies its endpoint. URL validation checks syntax, not network isolation. |
| `Pdf:Gotenberg:TimeoutSeconds` | `30`; integer 1–300. One deadline covers headers and response-body streaming. |
| `Pdf:Gotenberg:MaxRequestBytes` | `26214400` (25 MB); positive. Counts UTF-8 HTML plus asset bytes, not multipart overhead. |
| `Pdf:Gotenberg:MaxPdfBytes` | `26214400` (25 MB); positive; enforced with or without Content-Length. |
| `Files:Generation:ProcessingLeaseMinutes` | `10`; integer 1–240. |
| `Storage:Provider` | Required with Files: `Local` or `S3Compatible`. Development sets `Local` with `Storage:Local:RootPath = artifacts/storage`; the Docker profile does not set a storage provider. |
| Other `Storage:*` | See [file storage](file-storage.md): size cap defaults to 25 MB. Local requires `Storage:Local:RootPath`; S3 requires region, bucket and credentials (plus `Storage:S3:ServiceUrl` for a custom endpoint). The Docker profile supplies no Local root. |

Startup rejects missing storage with `Files module requires Storage:Provider to be configured.` and missing PDF URL with `Files module requires Pdf:Gotenberg:BaseUrl to be configured.` Invalid renderer or lease options also fail validation on startup, even without owner templates. Standalone `AddPdfRendering` registers nothing when the URL is absent; that does **not** make the Files module optional at runtime.

The API registers `AddPdfRendering(configuration, builder => builder.RemoveAllResilienceHandlers())` for both renderer and health clients. Preserve this host opt-out: ServiceDefaults' 10-second attempt timeout and POST retries would conflict with the renderer's own deadline and job-owned retries. Redirects are disabled. Non-success response bodies are not read into error messages.

## Security and assets

- Upload CSS, fonts and images as `PdfAsset` bytes; HTML references their relative file names, **never remote URLs**. The renderer uploads HTML as `index.html` to `POST /forms/chromium/convert/html`.
- At most 100 assets; names are unique case-insensitively, at most 255 UTF-8 bytes, not `index.html`, and contain no separators, `..`, colon or control characters. A missing referenced asset can still produce a PDF; rendering success is not an asset-completeness check.
- Keep the exact service flags: `--chromium-deny-public-ips=true --chromium-deny-private-ips=true --chromium-disable-javascript=true`. Compose, Aspire and contract tests also set `--api-timeout=60s`.
- Gotenberg is internal only, never publicly exposed. Compose binds `127.0.0.1:3000:3000`; production network isolation is the adopter's responsibility. Do not rely on URL validation as an SSRF firewall.
- Never log HTML, model values, provider error descriptions or exception text. Generation logs only file/status identifiers and exception **type names**; the renderer logs status/byte counts. Hangfire receives sanitized retry exceptions without unsafe inner exceptions. Owner providers must keep the same discipline.

## Local development and tests

| Runtime | Setup and health |
|---|---|
| Compose | `docker compose up -d` starts the pinned `gotenberg` service. `GET http://localhost:3000/health` is its health endpoint. Run the API with `dotnet run --project src/Api --launch-profile docker` and explicitly supply storage configuration (for example environment variables `Storage__Provider=Local` and `Storage__Local__RootPath=artifacts/storage`). |
| Aspire | `dotnet run --project src/AppHost` starts Gotenberg, waits for its `/health` check, and supplies `Pdf__Gotenberg__BaseUrl` to the API. Use the dashboard's assigned endpoint; port 3000 is the container target, not a fixed Aspire host port. Development storage defaults to Local. |
| Application health | The `gotenberg` check is tagged `ready`; unavailability reports Degraded with `PDF service is unavailable.` `/health/ready` still returns HTTP 200 for Degraded: inspect the dependency entry. It is not a liveness check. |

`docker-compose.full.yml` does not include Gotenberg or supply Files' storage/rendering configuration; provide those dependencies separately for a PDF-enabled deployment.

The image is `gotenberg/gotenberg:8.38.1-chromium@sha256:5da4ab7b8fe7326537369e17b661be765d9a2887f77722faacdbe6d55812fb96`. Compose, Aspire, Testcontainers and CI pre-pulls use that pin. Update them together and run the contract tests when upgrading.

| Suite | Coverage |
|---|---|
| [`UnitTests/Files`](../../tests/UnitTests/Files/) | Aggregate transitions and limits, safe messages, read arguments, startup requirements, provider bridge, lease and retry policy. |
| [`UnitTests/Pdf`](../../tests/UnitTests/Pdf/) | Multipart/page fields, input caps, response validation, status mapping, safe errors, deadlines including streaming, cancellation, no retries and host resilience opt-out, options and health. |
| [`IntegrationTests/Files`](../../tests/IntegrationTests/Files/) | Migration, metadata persistence, uniqueness/xmin, owner-scoped reads, Local URL fallback, safe storage errors; request/claim/render/store/completion pipeline, reuse/regeneration, concurrency, lease, retries, shutdown and one real Gotenberg render. |
| [`GotenbergContractTests`](../../tests/IntegrationTests/Pdf/GotenbergContractTests.cs) | Pinned real container: uploaded CSS/PNG and Unicode, page count, missing assets and network/JavaScript isolation with a reachable-host positive control. Startup failure fails the suite. |
| [`FilesModuleTests`](../../tests/ArchitectureTests/FilesModuleTests.cs) | Module isolation, read-port ownership/lifetime, Outbox participation, handler key and explicit job retry registration. |

`GotenbergRejectsUnsupportedPaperWidthThroughRenderer` is intentionally skipped: Gotenberg 8.38.1 returns **5xx**, not 4xx, for negative paper width, and typed requests cannot express malformed form fields. Unit tests cover 4xx-to-Rejected mapping; the skipped case is not evidence of a passing real-service 4xx contract.

## Limits and operations

- Default request, PDF and storage limits are each 25 MB. The returned PDF is buffered in memory, and S3 uploads also use in-memory staging; raising caps multiplies memory use under concurrency.
- One `PdfPageOptions` applies to the whole render: A4 (`8.27 × 11.7` inches), half-inch margins, background printing on, portrait by default. This is not a single-page-only renderer; content can span pages. No per-page option sets, header/footer API or advanced Chromium settings are exposed.
- Template version is resolved at execution and recorded on success, not pinned by the request event. Choose snapshots and stable idempotency keys deliberately.
- No public Files endpoints, retention workflow, sample business module or email-attachment integration is part of this feature.
- Inspect stuck jobs in the Admin-only `/hangfire` dashboard; lease expiry alone does not schedule recovery, but an early retry schedules one recovery run for the expiry time. Follow [Stuck or failed file generation](../operations/runbooks.md#stuck-or-failed-file-generation); never edit state, Outbox or Inbox rows by hand.

See [ADR 0004](../decisions/0004-files-module-and-pdf-generation.md) for the architectural choices.
