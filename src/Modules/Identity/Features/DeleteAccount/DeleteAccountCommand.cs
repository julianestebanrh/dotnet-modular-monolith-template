using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.DeleteAccount;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-01: Self-service account deletion.
/// Resolves the acting user via <c>ICurrentUser.UserId</c> (NOT from the
/// request body). The handler anonymizes PII and revokes refresh tokens
/// while preserving FK rows (audit/refresh-token rows survive).
/// </summary>
public sealed record DeleteAccountCommand() : ICommand<Success>;