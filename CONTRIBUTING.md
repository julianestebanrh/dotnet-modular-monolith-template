# Contributing

Follow the repository contract before changing implementation. This keeps a modular monolith from slowly becoming a shared-database monolith with hidden coupling.

## Read in order

1. [README.md](README.md) for setup and runtime choices.
2. [AGENTS.md](AGENTS.md) for non-negotiable technical rules.
3. [docs/README.md](docs/README.md) and the guide for the area you will change.
4. [FEATURES.md](FEATURES.md) when you need the template capability overview.

`CLAUDE.md` is a compatibility adapter for Claude tools and imports `AGENTS.md`; it is not a second contract.

## Workflow and conventions

Use the documented branch flow: start feature work from `develop` on a `feature/*` branch and propose it back to `develop`. Commit messages follow `type(scope)?: description`, with an optional lowercase scope using letters, numbers, `.`, `_`, or `-`. The repository installs Husky.Net hooks during `dotnet restore` outside CI; `commit-msg` validates commits and `pre-push` runs unit and architecture tests.

See [Developer workflow](docs/development/workflow.md) and [API and platform operations](docs/api-and-platform-operations.md) for the documented release and CI behavior.

## Required verification

Run the checks relevant to the changed area. The repository documents these test commands:

```bash
dotnet test tests/UnitTests/
dotnet test tests/ArchitectureTests/
dotnet test tests/IntegrationTests/ # requires Docker
```

When you change an email template, also run `bash scripts/check-email-templates.sh` (needs Node; see [email templates](docs/development/email-templates.md)).

Do not report a check as passing unless you ran it. For asynchronous Outbox effects, poll in integration tests rather than asserting results synchronously.

## Architecture and contract expectations

- Read the applicable guide before changing a module, persistence, security, testing, dependencies, or operations.
- Preserve module ownership, Contracts-only cross-module writes, Outbox delivery, and architecture-test boundaries.
- Use expected-error results rather than exceptions for expected application failures.
- Treat security behavior, audit markers, and test-enforced conventions as contractual.

## Documentation updates

Update the relevant guide, this contributor path, or the [decision log](docs/decisions/README.md) when a durable workflow, constraint, or entry point changes. Do not duplicate the technical contract; link to `AGENTS.md` and detailed guides instead.

## Definition of Done

- [ ] The change respects `AGENTS.md` and the applicable detailed guide.
- [ ] Relevant tests and required checks have been run and their results are known.
- [ ] New or changed behavior has appropriate tests, including architecture tests when boundaries are involved.
- [ ] Documentation and decision records reflect durable changes.
- [ ] No secrets, generated artifacts, or unrelated changes are included.
