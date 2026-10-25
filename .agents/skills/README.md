# Project Skills

Use this directory for reusable, project-specific agent workflows. Create each future skill at:

```text
.agents/skills/<skill-name>/SKILL.md
```

The directory name and the skill frontmatter `name` must match.

Skills are optional accelerators. They cannot be the only copy of a critical project rule: portable rules and context remain in the root [`AGENTS.md`](../../AGENTS.md), with enforcement in tests and CI where appropriate. Tools may require their own discovery support, so do not assume every tool automatically finds this directory.

Do not add separate rule or context folders. `AGENTS.md` is the portable rule and context entry point; separate folders would create ambiguous sources of truth and are not universally discovered.
