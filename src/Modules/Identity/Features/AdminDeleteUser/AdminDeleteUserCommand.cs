using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.AdminDeleteUser;

/// <summary>
/// Production-hardening PR-3 — REQ-UD-01 (admin path): An admin (with the
/// <c>users:manage</c> permission) anonymizes ANOTHER user. Self-target is
/// rejected with 400 — the self-service path is <c>DELETE auth/me</c>.
/// Audited by default via the shared pipeline (PR-2).
/// </summary>
public sealed record AdminDeleteUserCommand(Guid TargetUserId) : ICommand<Success>;