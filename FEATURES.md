# What's Inside This Template

A plain-language tour of what you get out of the box. No code, no jargon you need a
CS degree for — if you want the deep technical details, the links at the bottom
point to the full documentation.

---

## 🔐 Login & Account Security

- **Full login system, ready to use** — sign up, log in, log out, "forgot my password", email confirmation. You don't build any of this from scratch.
- **Lost your confirmation email? Ask for another** — a "resend my confirmation link" request answers the same way whether or not the address has an account, and is rate limited so it cannot be used to spam someone.
- **Can't be tricked into revealing who has an account** — a hacker trying random emails on the login or password-reset forms gets the exact same response whether the account exists or not, so they can't build a list of your real users.
- **Automatic brute-force protection** — repeated failed login attempts get slowed down and eventually blocked, and this tracks the *account* being attacked, not just the attacker's network address, so someone can't dodge the limit by switching IP addresses or using a botnet.
- **Instant "kick out" on logout** — when a user logs out, their session is truly dead right away, not just "expires eventually."
- **Locks accounts after repeated wrong passwords** — 5 failed attempts locks the account for 15 minutes, protecting against someone guessing passwords.
- **Passwords are never stored or logged in readable form** — they're one-way scrambled (hashed), and the system is built so a plain password can never accidentally end up in a log file or an internal activity record.
- **Every important action is recorded (audit trail)** — who did what, when — with an automatic safety net that hides passwords/secrets from that record even if a developer forgets to.
- **Admin actions are separated from regular user actions** — regular users and admins go through different permission checks; an admin can't accidentally (or maliciously) delete their own admin account through the admin tools.
- **Users can export or delete their own data** — supports "give me my data" and "delete my account" requests (the kind of thing privacy regulations like GDPR expect).

## 🌐 Website & Traffic Protection

- **Forces secure connections (HTTPS)** — browsers are told to always use the secure, encrypted connection to your site, and to remember that for two years, so an old bookmark or typed-in link can never accidentally load the insecure version.
- **Built-in protection against common website attacks** — clickjacking (trickery to make you click something disguised as something else), content-sniffing tricks, and other browser-level attacks are blocked automatically on every page your API serves.
- **Traffic limits that make sense for what they protect** — login attempts, admin actions, and personal-data exports each have their own separate "how many times per minute/hour" limit, tuned to what's actually risky for each one, instead of one blanket rule for everything.
- **Understands when it's behind a proxy/load balancer** — correctly figures out the real visitor's address even when traffic passes through infrastructure in front of it, without which the traffic-limit protections above could be fooled.

## 🏗️ How the Code Is Organized

- **"Modular monolith" architecture** — think of it as several independent mini-applications (user accounts, notifications, admin tools, and an optional example feature) that live together in one deployable app today, but are cleanly separated enough that any of them could become its own separate service later without a rewrite.
- **Each module has its own private data area** — no part of the system can secretly reach into another part's database data; they only talk through well-defined channels.
- **A working example feature included** — a small, complete, real feature (not a toy) that shows how to build something new the same way, and can be removed with one flag if you don't need it.
- **Clear separation between "business rules" and "technical plumbing"** — the logic that matters to your business isn't tangled up with database/caching/infrastructure code, which makes it easier to test and change either side independently.

## 📬 Reliable Background Work

- **Good-looking emails with a plain-text fallback** — welcome, confirm-email and password-reset messages go out as designed HTML with a text version for clients that cannot show it; the designs live in editable template files, not in code, and a local inbox (Mailpit) lets you preview them.
- **Files go wherever you choose** — store documents on disk or in any S3-compatible service (AWS, Cloudflare R2, MinIO and similar) by changing one setting; a local test storage server comes with the project.
<!--#if (IncludePdf)-->
- **Optional PDF generation that runs in the background** — generate documents from your module's templates, track when they are ready or failed, and let that module decide who can download them. Enable with `--include-pdf`; [Files and PDF](docs/development/files-and-pdf.md) explains the internal rendering service and storage setup.
<!--#endif-->
- **Events never get lost, even if something crashes** — e.g., "a new user just signed up" reliably triggers "send them a welcome email," even if the server restarts in the middle of the process.
- **Protection against repeat work** — built-in deduplication helps prevent the same event from being handled twice when the system retries it; handlers are still designed to be safe if delivery repeats.
- **A dashboard to see scheduled/background jobs**, locked down so only admins can view it.

## ⚡ Performance & Scale Features

- **Fast lists no matter how much data you have** — pages of results load quickly whether there are 10 items or 10 million, using a technique that scales instead of getting slower over time.
- **Smart caching** — frequently-requested data is temporarily remembered so repeat requests come back instantly instead of hitting the database every time.
- **Feature flags** — new features can be turned on or off for users without redeploying the app.
- **API versioning built in** — you can release an improved version of an endpoint without breaking apps that still use the older version.

## 🧪 Automated Tests Included

- **265+ automated tests come with the template**, covering three different angles:
  - Fast checks that individual pieces of logic work correctly
  - Checks that the *architecture rules themselves* are never broken (e.g., "module A is not allowed to peek into module B's database")
  - Full realistic tests that spin up a real database and cache and test the whole thing end-to-end
- **Local checks are built in** — commit hooks run selected fast checks. A team must enable and adapt one of the included pipeline references before tests run automatically for its hosted changes.

## 🛠️ Developer Experience

- **One command starts everything** — the app, the database, and the cache all start together for local development (or a Docker-based alternative if you prefer that).
- **Interactive API documentation website** — a clickable page listing every endpoint where you can try requests directly in the browser, always up to date with the real code.
- **Consistent commit messages, enforced automatically** — configured reference pipelines can use those messages to generate release version numbers, so teams do not need to bump them by hand.
- **Reference automation assets** — GitHub Actions workflows and a Jenkinsfile show a starting point for testing and release automation. Your team configures and owns the provider, credentials, environments, approvals, deployment, and operations.

## 📊 Visibility Into What's Happening

- **Health checks** — the app can report "I'm fine" or "my database connection is down" before your users notice something's wrong.
- **Built-in logging, tracing, and metrics** — the application emits operational signals that your team can connect to its chosen monitoring tools during adoption.

## 🐳 Local Runtime and Adoption

- **Ready-made local Docker setup** — run the application, database, and cache together during development.
- **A portable starting point** — teams decide how to operate the application in their own environments, including deployment, secrets, monitoring, approvals, and rollback.
- **Reference pipeline assets require adoption-specific setup** — configure the selected CI provider and operational integrations before using them for delivery.

---

## Want the deep technical version?

This file is the plain-language index. For engineers who need the real implementation
details, patterns, and gotchas:

| Document | What's in it |
|----------|---------------|
| [`README.md`](README.md) | How to install and run the project |
| [`AGENTS.md`](AGENTS.md) | The canonical developer contract — every pattern, rule, and lesson learned, with the tests that enforce each one |
| [`docs/README.md`](docs/README.md) | The complete documentation map for engineers and contributors |
| [`docs/architecture/overview.md`](docs/architecture/overview.md) | How the pieces fit together, with diagrams |
| [`docs/development/workflow.md`](docs/development/workflow.md) | Day-to-day developer workflow — adding features, adding modules, releasing |
| [`docs/architecture/module-communication.md`](docs/architecture/module-communication.md) | The rules for how modules are allowed to talk to each other |
| [`docs/architecture/outbox-vs-hangfire.md`](docs/architecture/outbox-vs-hangfire.md) | When to use which background-work tool |
| [`docs/architecture/misuse-guide.md`](docs/architecture/misuse-guide.md) | Common mistakes to avoid, and why |
