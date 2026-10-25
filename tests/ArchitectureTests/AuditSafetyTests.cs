using System.Reflection;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Enforces that credentials can never reach <c>shared.audit_logs</c> in plaintext.
///
/// Audit logging is DEFAULT-ON: <c>AuditCommandHandlerDecorator</c> wraps every command handler
/// and serializes the command into a jsonb column. The only thing standing between a password
/// property and the database is the <see cref="SensitiveDataAttribute"/> marker, which
/// <c>SensitiveDataRedactor</c> reflects on at audit time.
///
/// That marker is applied by hand. Without these tests nothing fails when someone forgets it —
/// the credential is simply written to the database and CI stays green. These tests convert
/// that silent leak into a build failure.
/// </summary>
public sealed class AuditSafetyTests
{
    private static readonly Assembly[] ModuleAssemblies =
    [
        typeof(Modules.Identity.AssemblyReference).Assembly,
        typeof(Modules.Notifications.AssemblyReference).Assembly,
        typeof(Modules.Administration.AssemblyReference).Assembly,
#if (SampleEnabled)
        typeof(Modules.Certificates.AssemblyReference).Assembly,
#endif
#if (IncludePdf)
        typeof(Modules.Files.AssemblyReference).Assembly,
#endif
#if (ExampleModule)
        typeof(Modules.Example.AssemblyReference).Assembly,
#endif
    ];

    /// <summary>
    /// Property-name fragments that indicate a credential. Matching is case-insensitive and
    /// substring-based, so "NewPassword", "CurrentPassword" and "ConfirmPassword" are all caught
    /// by "password".
    ///
    /// Deliberately precise rather than broad: a bare "code" fragment would flag CountryCode and
    /// PostalCode, and a rule that cries wolf gets suppressed. Add a fragment here when your
    /// domain introduces a new kind of secret.
    /// </summary>
    private static readonly string[] CredentialNameFragments =
    [
        "password",
        "passphrase",
        "secret",
        "token",
        "apikey",
        "privatekey",
        "credential",
        "otp",
        "cvv",
    ];

    /// <summary>
    /// Types the redactor can represent safely in the audit dictionary. Everything else is a
    /// complex type whose contents it would dump wholesale — see
    /// <see cref="CommandProperties_MustBeTypesTheRedactorCanSafelyRepresent"/>.
    /// </summary>
    private static readonly Type[] SafeScalarTypes =
    [
        typeof(string),
        typeof(Guid),
        typeof(DateTime),
        typeof(DateTimeOffset),
        typeof(DateOnly),
        typeof(TimeOnly),
        typeof(TimeSpan),
        typeof(decimal),
        typeof(Uri),
    ];

    private static IEnumerable<Type> AllCommandTypes() =>
        ModuleAssemblies.SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, IsInterface: false } &&
                        t.GetInterfaces().Any(i =>
                            i.IsGenericType &&
                            i.GetGenericTypeDefinition() == typeof(ICommand<>)));

    private static IEnumerable<PropertyInfo> PublicInstanceProperties(Type commandType) =>
        commandType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0);

    private static bool LooksLikeCredential(string propertyName) =>
        CredentialNameFragments.Any(fragment =>
            propertyName.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Any command property whose name reads like a credential must carry [SensitiveData].
    ///
    /// This is the guard that makes audit-by-default safe to ship in a template. A command such as
    /// <c>ChangePasswordCommand(string NewPassword)</c> without the attribute writes the plaintext
    /// password straight into shared.audit_logs, and every existing test still passes.
    ///
    /// Note the attribute must be written as <c>[property: SensitiveData]</c> on a positional
    /// record parameter. SensitiveDataAttribute targets AttributeTargets.Property only, so the
    /// bare form is a compile error rather than a silent miss — but the property: form is what
    /// the codebase uses and what this test observes.
    /// </summary>
    [Fact]
    public void CommandProperties_WithCredentialNames_MustCarrySensitiveDataAttribute()
    {
        var violations = AllCommandTypes()
            .SelectMany(commandType => PublicInstanceProperties(commandType)
                .Where(p => LooksLikeCredential(p.Name))
                .Where(p => p.GetCustomAttribute<SensitiveDataAttribute>(inherit: true) is null)
                .Select(p => $"{commandType.FullName}.{p.Name}"))
            .ToList();

        violations.Should().BeEmpty(
            because: "audit logging is default-on and serializes the whole command into " +
                     "shared.audit_logs, so every credential-shaped property must carry " +
                     "[property: SensitiveData] or its plaintext value is persisted. " +
                     "Add the attribute, or rename the property if it does not hold a secret");
    }

    /// <summary>
    /// Command properties must be scalars the redactor can represent safely.
    ///
    /// SensitiveDataRedactor does NOT recurse: it reads each public property and puts the value
    /// straight into the audit dictionary. A property of a complex type is therefore serialized
    /// whole, and any [SensitiveData] marker on the NESTED type is never consulted. A command such
    /// as <c>LoginCommand(Credentials Credentials)</c> would leak the nested password even though
    /// the nested property is correctly marked.
    ///
    /// Without this test the credential-name rule above gives false confidence: it only inspects
    /// top-level property names, so a secret one level down is invisible to it.
    ///
    /// If you genuinely need a nested type in a command, make the redactor recurse first — then
    /// relax this test. Do not suppress it.
    /// </summary>
    [Fact]
    public void CommandProperties_MustBeTypesTheRedactorCanSafelyRepresent()
    {
        var violations = AllCommandTypes()
            .SelectMany(commandType => PublicInstanceProperties(commandType)
                .Where(p => !IsSafelyRepresentable(p.PropertyType))
                .Select(p => $"{commandType.FullName}.{p.Name} ({p.PropertyType.Name})"))
            .ToList();

        violations.Should().BeEmpty(
            because: "SensitiveDataRedactor does not recurse into nested types or collections — " +
                     "it copies the value verbatim into the audit payload, ignoring any " +
                     "[SensitiveData] declared inside. Flatten the command into scalar " +
                     "properties, or teach the redactor to recurse before allowing this");
    }

    private static bool IsSafelyRepresentable(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;

        if (underlying.IsPrimitive || underlying.IsEnum)
            return true;

        if (SafeScalarTypes.Contains(underlying))
            return true;

        // Anything else is either a complex type or a collection, and both are unsafe for the same
        // reason: the redactor copies the value verbatim into the audit payload without inspecting
        // what is inside it. Allow-list only — an unknown type is a leak until proven otherwise.
        return false;
    }

    /// <summary>
    /// No command in the codebase may opt out of audit logging via <see cref="ISkipAudit"/>.
    ///
    /// <see cref="ISkipAudit"/> exists as an escape hatch (see its own XML doc: "fire-and-forget
    /// or high-frequency internal commands"), and <c>AuditCommandHandlerDecorator</c> honours it
    /// unconditionally — a command marked with it is never audited, which also means the
    /// credential-name guard above (<see cref="CommandProperties_WithCredentialNames_MustCarrySensitiveDataAttribute"/>)
    /// and the redactor-safety guard never run against it either, because there is no audit row
    /// for either guard to inspect. A future command that legitimately needs high-frequency,
    /// non-audited writes AND happens to carry a credential-shaped property would defeat the
    /// entire safety net silently — nothing else in this test class would ever see it.
    ///
    /// Today nothing in the codebase implements it. This test keeps it that way on purpose: if a
    /// future PR genuinely needs the escape hatch, it must consciously relax THIS test (and
    /// explain why the new command has no credential-shaped properties) rather than silently
    /// inheriting an unreviewed exemption.
    /// </summary>
    [Fact]
    public void NoCommand_ShouldImplementISkipAudit()
    {
        var violations = AllCommandTypes()
            .Where(t => typeof(ISkipAudit).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .ToList();

        violations.Should().BeEmpty(
            because: "ISkipAudit disables audit logging entirely for a command, which also " +
                     "disables the SensitiveData/redactor-safety guards above for it — a " +
                     "credential-shaped property on an audit-exempt command would leak with " +
                     "no test able to catch it. If a command genuinely needs this escape hatch, " +
                     "relax this test deliberately and document why the command has no " +
                     "credential-shaped properties");
    }
}
