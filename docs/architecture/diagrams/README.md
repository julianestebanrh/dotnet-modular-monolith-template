# Architecture diagrams

Use these code-backed, interactive maps to understand how the template is organized, how it runs, how its main flows behave and how to work in it. The JSON files are versioned sources; standalone HTML is generated into the git-ignored `artifacts/diagrams/` directory and is **not versioned or shipped in generated projects**.

## Choose a diagram

Start with the first row of the group that matches your question. Each rendered file is generated locally (see [Render all diagrams](#render-all-diagrams)).

### Structure and operation: what exists and how it runs

| Diagram | Type | What it answers | Source | Rendered file |
|---|---|---|---|---|
| System architecture | architecture | What runs in the host, what each module owns, and which infrastructure is external? | [JSON](system-architecture.architecture.json) | [system-architecture.html](../../../artifacts/diagrams/system-architecture.html) |
| Project structure | tree | Where does each kind of code live, and what folders does each module follow? | [JSON](project-structure.tree.json) | [project-structure.html](../../../artifacts/diagrams/project-structure.html) |
| Module communication | architecture | When do modules use transactional events versus read-only Shared ports? | [JSON](module-communication.architecture.json) | [module-communication.html](../../../artifacts/diagrams/module-communication.html) |
| Deployment topology | architecture | What does it take to run it: Aspire, Compose, the API container, Production gates and health endpoints? | [JSON](deployment-topology.architecture.json) | [deployment-topology.html](../../../artifacts/diagrams/deployment-topology.html) |
| Database schemas | erd | Which physical columns and keys exist in the selected application tables? | [JSON](database-schemas.erd.json) | [database-schemas.html](../../../artifacts/diagrams/database-schemas.html) |

### Flows: how requests and events behave

| Diagram | Type | What it answers | Source | Rendered file |
|---|---|---|---|---|
| Request pipeline | workflow | In what exact order do HTTP middleware and command/query decorators run? | [JSON](request-pipeline.workflow.json) | [request-pipeline.html](../../../artifacts/diagrams/request-pipeline.html) |
| Authentication flows | sequence | How do login, refresh rotation, logout and password reset behave, and what do they revoke? | [JSON](auth-flows.sequence.json) | [auth-flows.html](../../../artifacts/diagrams/auth-flows.html) |
| Outbox / Inbox flow | sequence | How do events reach their handlers with a lease claim, per-handler deduplication, retries and cleanup? | [JSON](outbox-inbox-flow.sequence.json) | [outbox-inbox-flow.html](../../../artifacts/diagrams/outbox-inbox-flow.html) |
<!--#if (SampleEnabled)-->
| Certificates end to end (`--include-sample`) | sequence | How does one owner request become a stored PDF, a delivery email and an authorized download? | [JSON](certificates-end-to-end.sequence.json) | [certificates-end-to-end.html](../../../artifacts/diagrams/certificates-end-to-end.html) |
<!--#endif-->
<!--#if (IncludePdf)-->
| PDF generation (`--include-pdf`) | sequence | How do owner references become a stored PDF and a `FileReady` event? | [JSON](files-pdf-generation.sequence.json) | [files-pdf-generation.html](../../../artifacts/diagrams/files-pdf-generation.html) |
| PDF failure and download (`--include-pdf`) | sequence | How does a failed generation reach the owner, and how does the owner read a file after authorizing the caller? | [JSON](files-pdf-access.sequence.json) | [files-pdf-access.html](../../../artifacts/diagrams/files-pdf-access.html) |
<!--#endif-->

### State: how persisted things change

| Diagram | Type | What it answers | Source | Rendered file |
|---|---|---|---|---|
| Outbox message lifecycle | lifecycle | How does a message move from pending through its lease to processed, retried or dead-lettered? | [JSON](outbox-message-lifecycle.lifecycle.json) | [outbox-message-lifecycle.html](../../../artifacts/diagrams/outbox-message-lifecycle.html) |
| Refresh token lifecycle | lifecycle | Which events make a refresh token active, rotated, expired or revoked with its family? | [JSON](refresh-token-lifecycle.lifecycle.json) | [refresh-token-lifecycle.html](../../../artifacts/diagrams/refresh-token-lifecycle.html) |
<!--#if (IncludePdf)-->
| FileRecord lifecycle (`--include-pdf`) | lifecycle | How do claims, leases, reuse, regeneration, recovery and failure change persisted state? | [JSON](file-record-lifecycle.lifecycle.json) | [file-record-lifecycle.html](../../../artifacts/diagrams/file-record-lifecycle.html) |
<!--#endif-->

### How to work: the rules of the road

| Diagram | Type | What it answers | Source | Rendered file |
|---|---|---|---|---|
| Developer workflow | workflow | How should a change be made day to day, from reading the guide to a green pull request? | [JSON](developer-workflow.workflow.json) | [developer-workflow.html](../../../artifacts/diagrams/developer-workflow.html) |
| Add a new module | workflow | Which steps does a new module need, in order, and which architecture test enforces each? | [JSON](add-new-module.workflow.json) | [add-new-module.html](../../../artifacts/diagrams/add-new-module.html) |
| Delivery pipeline | workflow | How do branches, CI workflows, GitVersion and releases fit together? | [JSON](delivery-pipeline.workflow.json) | [delivery-pipeline.html](../../../artifacts/diagrams/delivery-pipeline.html) |

## Render all diagrams

Requires Node.js, a Chromium-based browser for Archify's automated browser check, and the [Archify skill](https://github.com/tt-a1i/archify). Brave works through the explicit executable override below; it uses a temporary profile, not your normal browser profile. Run from the repository root; `skill` defaults to the global installation (`npx skills add tt-a1i/archify -g` installs it under `~/.agents/skills/archify`). No npm installation in this repository is needed.

```bash
skill="${ARCHIFY_SKILL:-$HOME/.agents/skills/archify}"
repo_root="$PWD"
# macOS Brave; omit this override when using Archify's Chrome/Chromium/Edge auto-discovery.
export ARCHIFY_CHROME="/Applications/Brave Browser.app/Contents/MacOS/Brave Browser"
run=$(date +%Y%m%d-%H%M%S)
for source in docs/architecture/diagrams/*.json; do
  stem=${source##*/}
  stem=${stem%.json}
  type=${stem##*.}
  slug=${stem%.*}
  quality=showcase
  if [ "$type" = erd ]; then quality=standard; fi
  node "$skill/bin/archify.mjs" finalize "$type" "$source" \
    "artifacts/diagrams/$slug.html" --repo-root "$repo_root" \
    --quality "$quality" --out-dir "artifacts/diagrams/work/$slug/$run" --json || break
done
```

Every source keeps `meta.output` relative to the repository root. Each `finalize` must exit zero: it validates source/schema evidence, delivers the HTML, checks artifact provenance and runs real-browser checks. Receipts live below `artifacts/diagrams/work/<slug>/`; a fresh run directory preserves evidence from earlier artifact bytes. Do not create a root `.archify/` folder or commit generated HTML. Automated checks do not imply human visual review.

The source's `meta.repository` pins the original template revision and credential-free origin. A generated project can read the HTML as a reference, but must refresh that identity and its source citations to its own committed code before using `--repo-root` verification there. Example is explicitly optional (`--ExampleModule`); remove its diagram elements when adapting a generated project that excludes it.

## Scope and reading notes

- **System map:** module-to-module assembly references are forbidden; dependencies terminate in Shared layers. Notifications is stateless and Administration has no module DbContext. Storage is independently optional: an absent `Storage:Provider` registers nothing. SeaweedFS is the development S3-compatible service, not an automatically selected provider.
- **Request map:** numbered middleware runs top-to-bottom; the exclusive query and command branches appear on the left and right, respectively. Commands are `Audit → Logging → Validation → Handler`; cacheable queries are `Cache → Logging → Handler`, standard queries omit Cache. Cache hits bypass inner logging/handler execution. Health endpoints, Development OpenAPI/Scalar and the protected Hangfire dashboard are noted separately from module endpoint dispatch.
- **Registration atomicity:** the user, its role and both Outbox rows are saved in one explicit transaction (`RegisterCommandHandler`, proven by `RegisterAtomicityTests`); the Outbox sequence notes it on the "Create user; add role" step.
- **Dispatcher claim:** each batch is claimed by one `UPDATE ... FOR UPDATE SKIP LOCKED ... RETURNING` that writes a five-minute `locked_until_utc` lease. The lease stays after the statement's row locks are released, so a second processor does not dispatch a message another one is still handling; it is cleared at the end of the pass and simply expires if the processor dies. Handlers still run in their own scopes and stay idempotent: delivery is at-least-once.
- **Actual event consumers:** registration emits both `UserRegisteredEvent` and `EmailConfirmationRequestedEvent`, producing two emails. `PasswordResetRequestedEvent` is enqueued only for an existing user, with a generic successful response either way. The optional `ExampleItemCreatedEvent` is currently consumed by Example itself, not Notifications.
- **ERD:** all physical columns of each selected table are shown, with SQL types and PK/FK/unique-index roles from the cited model snapshots. Migrations create quoted `identity."AspNetUsers"`, `"AspNetRoles"` and `"AspNetUserRoles"`; the conceptual name “users” is not a physical table name. Omitted Identity tables: `AspNetRoleClaims`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserTokens`. Migration-history and Hangfire-managed tables, nullability, defaults and nonunique indexes are outside this application-table map. No cross-schema FK is invented for item ownership, audit user ids or Inbox message ids. The dense ERD intentionally uses Archify's `standard` profile.
- **Auth maps:** `auth-flows` and `refresh-token-lifecycle` describe the implemented rules: hashed refresh lookup, rotation in one save with an `xmin` concurrency token (the losing concurrent writer is rejected), revoked-token reuse revoking every active token of that user, natural expiry rejecting only the presented token, and password reset revoking all refresh tokens. Access tokens already issued stay valid until their short expiry.
- **Message lifecycle:** `outbox-message-lifecycle` shows the lease claim, the three-failure dead-letter and the seven-day (Outbox) and thirty-day (Inbox) weekly cleanups. Invalid payloads (unknown type, null deserialization) are terminal shortcuts described in its cards.
- **How-to-work maps:** `developer-workflow` and `add-new-module` are guidance backed by `AGENTS.md`, the Husky hooks and the architecture tests. Test-first is requested practice, not hook-enforced. `delivery-pipeline` shows the branch workflows as implemented; its deployment jobs are placeholders.
- **Structure and topology:** `project-structure` shows the layout and conventions rather than every file. `deployment-topology` distinguishes Aspire, `docker-compose.yml` (infrastructure only) and `docker-compose.full.yml` (full stack), and the Production gates (trusted proxies, HTTPS base URL).
<!--#if (IncludePdf)-->
- **PDF-only maps:** available only with `--include-pdf`. Owner event emission, authorization/model lookup, completion handlers and the download endpoint are extension contracts, not a shipped production business owner. Files implementations and integration-test examples exist; no owner assembly or schema is invented. The generic owner is labelled accordingly. `Failed` remains retryable by the aggregate even after a terminal failure event; “terminal” describes the job's failure outcome, not a fifth or absorbing status. There is no periodic sweep: lease expiry lets a later invocation reclaim work, and an execution that finds a live claim schedules exactly one recovery run for the lease expiry, so an early retry is not silently consumed. Each attempt writes its own object key and the losing attempt deletes its upload. The lifecycle map shows that reclaim as a description on `Processing` (and in its card), not as a self-loop arrow, because the layout engine could not place a self-loop label cleanly; the generation sequence keeps long step explanations in a "Step details" card.
<!--#endif-->

## Update when code changes

1. Trace the affected entry point, registration, call/write site and failure conditions. Follow [module communication](../module-communication.md), [Outbox vs Hangfire](../outbox-vs-hangfire.md) and the [technical contract](../../../AGENTS.md); do not copy a stale prose sketch over executable code.
2. Update labels, conditions and topology in the relevant JSON. Every semantic element has `sources` pointing at inspected files; relationship evidence belongs on the calling/writing element. For schema changes, keep every physical column of each selected table and update key roles/foreign-key targets.
3. Pin `meta.repository` to the committed revision that actually contains those source bytes. Do not cite dirty working-tree changes as evidence for an earlier commit. Keep `meta.output` unchanged and portable.
4. Run `finalize` again with a fresh evidence directory. Resolve nonzero exits within Archify's bounded repair policy; keep requested semantics, exact messages and optional-feature labels. Record omissions instead of silently deleting meaning to pass layout checks.
5. Review source and documentation changes together; check `git diff --check` and confirm HTML remains ignored with `git check-ignore artifacts/diagrams/x.html`.
<!--#if (IncludePdf)-->
6. For PDF-only additions, retain `skipPdf` exclusions in `.template.config/template.json` and standalone `IncludePdf` conditional markers around whole Markdown rows or paragraphs. The three PDF JSON sources (`files-pdf-generation`, `files-pdf-access`, `file-record-lifecycle`) must not be emitted without `--include-pdf`.
<!--#endif-->
