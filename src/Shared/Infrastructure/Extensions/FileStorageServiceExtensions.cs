using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Storage;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class FileStorageServiceExtensions
{
    /// <summary>
    /// Registers singleton byte storage and startup-validated Storage options. Absent Storage:Provider
    /// registers nothing; a present but empty/unknown value fails validation. Local relative roots
    /// resolve against AppContext.BaseDirectory. S3 credentials are read only from configuration.
    /// </summary>
    public static IServiceCollection AddFileStorage(this IServiceCollection services, IConfiguration configuration)
    {
        if (configuration["Storage:Provider"] is null) return services;
        services.AddOptions<FileStorageOptions>().Bind(configuration.GetSection("Storage")).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<FileStorageOptions>, FileStorageOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        if (configuration["Storage:Provider"] == "S3Compatible")
        {
            services.TryAddSingleton<IAmazonS3>(sp => CreateClient(sp.GetRequiredService<IOptions<FileStorageOptions>>().Value.S3));
        }
        services.TryAddSingleton<IFileStorage>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<FileStorageOptions>>();
            return options.Value.Provider == "S3Compatible"
                ? new S3CompatibleFileStorage(sp.GetRequiredService<IAmazonS3>(), options, sp.GetRequiredService<TimeProvider>())
                : new LocalFileStorage(options);
        });
        return services;
    }

    private static AmazonS3Client CreateClient(S3StorageOptions options)
    {
        try
        {
            var config = new AmazonS3Config
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region),
                ForcePathStyle = options.ForcePathStyle ?? options.ServiceUrl is not null,
                AuthenticationRegion = options.AuthenticationRegion
            };
            if (options.ServiceUrl is not null) config.ServiceURL = options.ServiceUrl;
            return new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), config);
        }
        catch (Exception ex) when (ex is AmazonClientException or ArgumentException)
        { throw new FileStorageException(FileStorageFailure.ProviderFailure, true); }
    }
}
