using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Infrastructure.Auditing;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static partial class DataProtectionKeyRingExtensions
{
    private const string CertificatePathKey = "DataProtection:KeyProtection:CertificatePath";
    private const string CertificatePasswordKey = "DataProtection:KeyProtection:CertificatePassword";

    /// <summary>Persists the shared application key ring in PostgreSQL.</summary>
    /// <remarks>
    /// In Production, set DataProtection:KeyProtection:CertificatePath to a PKCS#12 certificate
    /// and supply CertificatePassword through configuration (for example, a secret store).
    /// All instances need the same database, application name and certificate private key.
    /// Retain the key ring and old certificates: losing either prevents decryption of existing payloads.
    /// Without a certificate, keys are unencrypted at rest; Production logs a startup warning.
    /// Development needs no certificate. Never commit a certificate password to configuration files.
    /// </remarks>
    public static IServiceCollection AddDataProtectionKeyRing(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var builder = services.AddDataProtection()
            .SetApplicationName("ModularMonolith")
            .PersistKeysToDbContext<SharedAuditDbContext>();

        var certificatePath = configuration[CertificatePathKey];
        if (!string.IsNullOrWhiteSpace(certificatePath))
        {
            // Data Protection retains the certificate for the lifetime of the key ring.
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                certificatePath, configuration[CertificatePasswordKey]);
            builder.ProtectKeysWithCertificate(certificate);
        }

        services.AddHostedService(sp => new KeyProtectionStartupWarning(
            configuration,
            sp.GetRequiredService<IHostEnvironment>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DataProtectionKeyRingExtensions).FullName!)));

        return services;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Data Protection keys are persisted without encryption at rest. " +
                  "Configure DataProtection:KeyProtection:CertificatePath and " +
                  "DataProtection:KeyProtection:CertificatePassword in Production.")]
    private static partial void LogUnprotectedKeys(ILogger logger);

    private sealed class KeyProtectionStartupWarning(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (environment.IsProduction() && string.IsNullOrWhiteSpace(configuration[CertificatePathKey]))
                LogUnprotectedKeys(logger);

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
