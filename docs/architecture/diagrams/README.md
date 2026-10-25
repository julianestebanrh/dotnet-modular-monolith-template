# Architecture diagrams

Use these code-backed, interactive maps to understand the host, request path, module boundaries and persistence. The JSON files are versioned sources; standalone HTML is generated into the git-ignored `artifacts/diagrams/` directory and is **not versioned or shipped in generated projects**.

## Choose a diagram

| Diagram | Type | What it answers | Source | Rendered file |
|---|---|---|---|---|
| System architecture | architecture | What runs in the host, what each module owns, and which infrastructure is external? | [JSON](system-architecture.architecture.json) | [system-architecture.html](../../../artifacts/diagrams/system-architecture.html) |
| Request pipeline | workflow | In what exact order do HTTP middleware and command/query decorators run? | [JSON](request-pipeline.workflow.json) | [request-pipeline.html](../../../artifacts/diagrams/request-pipeline.html) |
| Module communication | architecture | When do modules use transactional events versus read-only Shared ports? | [JSON](module-communication.architecture.json) | [module-communication.html](../../../artifacts/diagrams/module-communication.html) |
| Outbox / Inbox flow | sequence | How do registration events reach SMTP, with per-handler deduplication and retries? | [JSON](outbox-inbox-flow.sequence.json) | [outbox-inbox-flow.html](../../../artifacts/diagrams/outbox-inbox-flow.html) |
| Database schemas | erd | Which physical columns and keys exist in the selected application tables? | [JSON](database-schemas.erd.json) | [database-schemas.html](../../../artifacts/diagrams/database-schemas.html) |
<!--#if (IncludePdf)-->
| PDF generation (`--include-pdf`) | sequence | How do owner references become a stored PDF and a `FileReady` event? | [JSON](files-pdf-generation.sequence.json) | [files-pdf-generation.html](../../../artifacts/diagrams/files-pdf-generation.html) |
| PDF failure and download (`--include-pdf`) | sequence | How does a failed generation reach the owner, and how does the owner read a file after authorizing the caller? | [JSON](files-pdf-access.sequence.json) | [files-pdf-access.html](../../../artifacts/diagrams/files-pdf-access.html) |
| FileRecord lifecycle (`--include-pdf`) | lifecycle | How do claims, leases, reuse, regeneration and failure change persisted state? | [JSON](file-record-lifecycle.lifecycle.json) | [file-record-lifecycle.html](../../../artifacts/diagrams/file-record-lifecycle.html) |
<!--#endif-->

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
- **Registration save order:** the Outbox sequence's “Create user; add role” step has a revision-specific note. After a transaction change is committed and verified, update that one note and the source pin; do not treat the snapshot as a permanent property.
- **Dispatcher locking:** the dispatcher issues `FOR UPDATE SKIP LOCKED`, but no explicit transaction spanning fetch and handler execution is visible at the pinned revision; the diagram does not assert a stronger lock-lifetime guarantee. No runtime code is changed here.
- **Actual event consumers:** registration emits both `UserRegisteredEvent` and `EmailConfirmationRequestedEvent`, producing two emails. `PasswordResetRequestedEvent` is enqueued only for an existing user, with a generic successful response either way. The optional `ExampleItemCreatedEvent` is currently consumed by Example itself, not Notifications.
- **ERD:** all physical columns of each selected table are shown, with SQL types and PK/FK/unique-index roles from the cited model snapshots. Migrations create quoted `identity."AspNetUsers"`, `"AspNetRoles"` and `"AspNetUserRoles"`; the conceptual name “users” is not a physical table name. Omitted Identity tables: `AspNetRoleClaims`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserTokens`. Migration-history and Hangfire-managed tables, nullability, defaults and nonunique indexes are outside this application-table map. No cross-schema FK is invented for item ownership, audit user ids or Inbox message ids. The dense ERD intentionally uses Archify's `standard` profile.
<!--#if (IncludePdf)-->
- **PDF-only maps:** available only with `--include-pdf`. Owner event emission, authorization/model lookup, completion handlers and the download endpoint are extension contracts, not a shipped production business owner. Files implementations and integration-test examples exist; no owner assembly or schema is invented. The generic owner is labelled accordingly. `Failed` remains retryable by the aggregate even after a terminal failure event; “terminal” describes the job's failure outcome, not a fifth or absorbing status. Lease expiry enables a later invocation to reclaim work; it does not schedule one. The lifecycle map shows that reclaim as a description on `Processing` (and in its card), not as a self-loop arrow, because the layout engine could not place a self-loop label cleanly; the generation sequence keeps long step explanations in a "Step details" card.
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
