# Documentation Map

Use this page to navigate the repository documentation. [`../AGENTS.md`](../AGENTS.md) is the canonical portable technical contract; these guides provide the rationale, procedures, test references, and examples behind it.

## Start here

| Audience | Read | Purpose |
|---|---|---|
| Evaluating or running the template | [`../README.md`](../README.md) | Installation, local runtime, testing, and delivery overview. |
| Understanding template capabilities | [`../FEATURES.md`](../FEATURES.md) | Plain-language feature tour. |
| Contributing a change | [`../CONTRIBUTING.md`](../CONTRIBUTING.md) | Read order, verification, conventions, and Definition of Done. |
| Changing implementation | [`../AGENTS.md`](../AGENTS.md) | Non-negotiable architecture, security, persistence, and delivery rules. |
| Working with an AI-assisted tool | [Working with agents](ai/working-with-agents.md) | Tool-neutral repository workflow and evidence expectations. |

## Guide map

### Architecture

| Guide | Purpose |
|---|---|
| [Overview](architecture/overview.md) | Module and shared-layer responsibilities, data flow, database layout, and technology stack. |
| [Architecture diagrams](architecture/diagrams/README.md) | Interactive, code-backed maps with versioned JSON sources and local HTML rendering instructions. |
| [Module communication](architecture/module-communication.md) | The only permitted synchronous and asynchronous cross-module interaction patterns. |
| [Outbox vs Hangfire](architecture/outbox-vs-hangfire.md) | Choosing transactional events, scheduled jobs, or both. |
| [Misuse guide](architecture/misuse-guide.md) | Forbidden shortcuts, why they fail, and the tests that prevent them. |

### Development

| Guide | Purpose |
|---|---|
| [Application patterns](development/application-patterns.md) | Mapster, `TimeProvider`, fire-and-forget work, pagination, caching, and CQRS error handling. |
| [Persistence and migrations](development/persistence-and-migrations.md) | DbContext, EF Core, Outbox/Inbox persistence, retries, and forward-only migrations. |
| [Identity and security](development/identity-and-security.md) | JWT, anti-enumeration, token revocation, headers, proxies, lockout, auditing, and rate limiting. |
| [File storage](development/file-storage.md) | `IFileStorage`, Local and S3-compatible providers, configuration, local SeaweedFS, and the contract tests. |
<!--#if (IncludePdf)-->
| [Files and PDF](development/files-and-pdf.md) | Optional Files module: owner templates/providers, reference-only requests, generation states/retries, authorized downloads and internal Gotenberg. |
<!--#endif-->
<!--#if (SampleEnabled)-->
| [Certificates sample](development/samples-certificates.md) | Optional owner reference: request a PDF, handle completion, authorize downloads and request document email; copying and removal guidance. |
<!--#endif-->
| [Email templates](development/email-templates.md) | Notifications email composition, MJML/Liquid templates, SMTP headers, and the CI sync check. |
| [Dependency management](development/dependency-management.md) | Central Package Management, overrides, and package pins. |
| [Testing](development/testing.md) | Testcontainers fixture behavior, fakes, polling, tokens, and data isolation. |
| [Workflow](development/workflow.md) | Setup and end-to-end feature workflow examples. |

### Operations, AI collaboration, and decisions

| Guide | Purpose |
|---|---|
| [API and platform operations](api-and-platform-operations.md) | Versioning, Aspire, Docker, Hangfire operations, CI/CD, coverage, and releases. |
| [Production deployment checklist](operations/deployment-checklist.md) | Operator checklist for production configuration, deployment verification, and rollback boundaries. |
| [Production operations runbooks](operations/runbooks.md) | Incident response procedures for health, dependencies, background processing, JWT rotation, and rate-limit abuse. |
| [Outbox observability](operations/outbox-observability.md) | Outbox metrics, alert candidates and log signals for background delivery. |
| [Security automation](operations/security-automation.md) | Dependency update proposals, vulnerability gates, adopter-owned protections and private-report response. |
| [Scaling and recovery](operations/scaling-and-recovery.md) | Multi-instance boundaries, serialized migration rollout, data/retention inventory and isolated dump/restore rehearsal. |
| [Working with agents](ai/working-with-agents.md) | Repository-specific, tool-neutral guidance for AI-assisted work. |
| [Decision log](decisions/README.md) | ADR format and the record of durable project decisions. |
<!--#if (IncludePdf)-->
| [ADR 0004: Files and PDF](decisions/0004-files-module-and-pdf-generation.md) | Why generation is optional, owner-defined, reference-only and isolated behind internal Gotenberg. |
<!--#endif-->
<!--#if (SampleEnabled)-->
| [ADR 0005: Certificates sample](decisions/0005-samples-certificates.md) | Why cross-module document delivery belongs in an optional owner sample without module assembly dependencies. |
<!--#endif-->

## Read before changing

| Change | Read first |
|---|---|
| Module boundaries, events, Outbox, Inbox, or notifications | [`../AGENTS.md`](../AGENTS.md), [module communication](architecture/module-communication.md), [Outbox vs Hangfire](architecture/outbox-vs-hangfire.md) |
| DbContexts, EF mappings, filters, retries, or migrations | [Persistence and migrations](development/persistence-and-migrations.md) |
| Authentication, authorization, tokens, headers, proxies, or rate limits | [Identity and security](development/identity-and-security.md) |
| Mapping, time, caching, pagination, or background side effects | [Application patterns](development/application-patterns.md) |
| Endpoints, Aspire, Docker, CI, releases, or deployment | [API and platform operations](api-and-platform-operations.md) |
| Stored files, `IFileStorage`, or object-storage settings | [File storage](development/file-storage.md) |
<!--#if (IncludePdf)-->
| Files module, PDF templates, generation, or access | [Files and PDF](development/files-and-pdf.md) |
<!--#endif-->
<!--#if (SampleEnabled)-->
| Certificates sample, owner PDF requests, completion, or document delivery | [Certificates sample](development/samples-certificates.md), [ADR 0005](decisions/0005-samples-certificates.md) |
<!--#endif-->
| Email bodies, templates, or SMTP settings | [Email templates](development/email-templates.md) |
| NuGet packages or build properties | [Dependency management](development/dependency-management.md) |
| Test infrastructure or asynchronous side effects | [Testing](development/testing.md) |
| Architecture rationale and forbidden shortcuts | [Overview](architecture/overview.md), [Misuse guide](architecture/misuse-guide.md) |

Prefer linking to these primary guides instead of copying their rules into feature-specific documents.
