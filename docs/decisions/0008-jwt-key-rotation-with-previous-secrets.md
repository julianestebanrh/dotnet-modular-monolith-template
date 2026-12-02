# Rotate the JWT signing secret through validation-only previous secrets and a key id

**Status:** Accepted

## Context

Access tokens are HS256 JWTs signed with a single `JwtSettings:Secret`. Changing that secret invalidated every outstanding access token at once, so rotating it after a suspected leak, an offboarding or on a schedule meant logging everyone out, and operators avoided doing it. The validator also had no way to tell which secret signed a token, so accepting two secrets meant trying each one.

Constraints: the secret must never reach a committed file; refresh tokens are opaque database values and do not depend on the signing key; the access-token lifetime is short (`AccessTokenMinutes`, 15 by default); token validation must keep `ClockSkew` at zero and must not weaken signature checks.

Alternatives considered:

- **Disable signature validation or accept any key during rotation.** Rejected: it opens a window where forged tokens are accepted.
- **Switch to asymmetric keys with a JWKS endpoint.** A larger change with its own key storage and distribution; HS256 with a shared secret is what the template ships and no consumer outside the API validates its tokens.
- **Rotate by forcing a logout.** It works, but it is the behaviour operators were avoiding.

## Decision

- New tokens are always signed with `JwtSettings:Secret` and carry a `kid` header: the first 16 hexadecimal characters of the SHA-256 of that secret. The `kid` discloses nothing a token holder could not already test offline against the HMAC.
- `JwtSettings:PreviousSecrets` lists earlier secrets that are accepted for **validation only**, never for signing. The validation parameters list the current key first and then every previous key; a token that carries a `kid` is matched to the key with that id.
- Startup validation (`ValidateOnStart`) requires the current secret to be at least 32 bytes and `PreviousSecrets` to hold at most 5 distinct secrets of at least 32 bytes each, none equal to `Secret`. An invalid configuration stops the host instead of failing on the first login.
- Rotation procedure: move the current secret to `JwtSettings__PreviousSecrets__0`, set the new `JwtSettings__Secret`, deploy, and remove the old entry once `AccessTokenMinutes` have passed since the rollout. Both values come from the secret store, never from `appsettings.json`.

## Consequences

- A secret can be rotated without ending live sessions, and a leaked secret can be retired by removing it from `PreviousSecrets` after one access-token lifetime. Removing it earlier invalidates tokens it signed, which is the intended emergency lever.
- Every previous secret stays valid for validation until removed, so an operator who forgets to remove one keeps accepting tokens signed with it. Keep the list short and review it after each rotation.
- Tokens issued before this change have no `kid`; the validator tries them against every configured key, so they stay valid until they expire. This also means a token without a `kid` is checked against all keys, which costs one HMAC per configured key.
- The `kid` and previous secrets add no database state. Refresh tokens are unaffected.
- This is not an asymmetric-key design: any service that must validate tokens needs the shared secret.
- Never relax signature validation to make a rotation easier; use `PreviousSecrets`.

## Evidence

- `JwtSigningKeys`, `JwtSettings`, `JwtService`, startup validation in `IdentityModule`
- `JwtKeyRotationTests` (rotation window and retirement)
- [Identity and security](../development/identity-and-security.md)
