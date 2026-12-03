# Working with Agents

AI-assisted tools can help with repository work, but they do not replace repository evidence, the technical contract, or tests.

## Initial reading path

Before proposing or changing implementation, read in this order:

1. [`../../AGENTS.md`](../../AGENTS.md) for the portable technical contract.
2. [`../../README.md`](../../README.md) for setup and runtime context.
3. [`../README.md`](../README.md) to select the detailed guides for the change.

Read the relevant guide named in `AGENTS.md` before modifying that area. Treat architecture tests, security tests, and repository configuration as evidence of the contract.

## Optional accelerators

Persistent memory and skills may speed up work, but both are optional. When memory is unavailable or incomplete, inspect the repository history, code, tests, and documentation. Ask for clarification only when that evidence cannot resolve a material decision safely.

If a tool supports skills, use a project skill only when it matches a real reusable workflow. Add future skills using the [project skills scaffold](../../.agents/skills/README.md). Not all tools autodiscover that directory, so no repository rule may depend on it.

## Extending the template

Use one location for each kind of information to avoid competing sources of truth:

| Need | Canonical location |
|---|---|
| Universal rule | Root [`AGENTS.md`](../../AGENTS.md) with enforcement in tests and CI where appropriate. |
| Detailed or topic-specific guidance | [`docs/`](../README.md). |
| Reusable workflow | [`.agents/skills/`](../../.agents/skills/README.md). |
| Historical architectural rationale | [`docs/decisions/`](../decisions/README.md). |

`AGENTS.md` is the portable rule and context entry point. Do not create separate rule or context folders: they create ambiguous sources and are not universally discovered by agent tools.

## Evidence and verification

- Keep changes scoped to the request and preserve module boundaries.
- Read affected code and tests before claiming how behavior works.
- Run the narrowest relevant verification, then broader required checks when the change warrants them.
- Report commands actually run and their results. Do not claim unrun tests pass.
- Update documentation when a durable workflow, constraint, or entry point changes.

For contributor expectations, see [`../../CONTRIBUTING.md`](../../CONTRIBUTING.md).
