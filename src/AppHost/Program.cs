var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume()
    .WithPgAdmin();

var db = postgres.AddDatabase("appdb");

var redis = builder.AddRedis("redis")
    .WithDataVolume()
    .WithRedisCommander();

// Dev-only mail catcher: SMTP on 1025, inbox UI on 8025.
var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "v1.31.6")
    .WithEndpoint(port: 1025, targetPort: 1025, name: "smtp")
    .WithHttpEndpoint(port: 8025, targetPort: 8025, name: "http")
    .WithHttpHealthCheck("/livez");

// Dev-only S3-compatible storage (SeaweedFS). Credentials are the public placeholders in
// docker/seaweedfs/s3.json; the API does not use it until Storage:Provider=S3Compatible is configured.
builder.AddContainer("seaweedfs", "chrislusf/seaweedfs", "4.48")
    .WithImageSHA256("4e61d15fd35994cb1e43e1e553dff106794841fd9a99ade2fc8c8bfce4d7872d")
    .WithArgs("server", "-dir=/data", "-ip.bind=0.0.0.0", "-s3", "-s3.config=/etc/seaweedfs/s3.json")
    .WithBindMount("../../docker/seaweedfs", "/etc/seaweedfs", isReadOnly: true)
    .WithVolume("seaweedfs-data", "/data")
    .WithHttpEndpoint(port: 8333, targetPort: 8333, name: "s3")
    .WithHttpHealthCheck("/healthz", endpointName: "s3");

#if (IncludePdf)
// Internal only. Assets are uploaded, so Chromium never needs the network or JavaScript.
var gotenberg = builder.AddContainer("gotenberg", "gotenberg/gotenberg", "8.38.1-chromium")
    .WithImageSHA256("5da4ab7b8fe7326537369e17b661be765d9a2887f77722faacdbe6d55812fb96")
    .WithArgs("gotenberg", "--api-timeout=60s", "--chromium-deny-private-ips=true", "--chromium-deny-public-ips=true", "--chromium-disable-javascript=true")
    .WithHttpEndpoint(targetPort: 3000, name: "http")
    .WithHttpHealthCheck("/health");
#endif

// The "http" launch profile (Api/Properties/launchSettings.json) sets ASPNETCORE_ENVIRONMENT=Development and port 5000.
// Without it Aspire picks the first profile ("docker"), which is meant for the Docker Compose flow.
var api = builder.AddDotnetProject("api", "../Api/ModularMonolith.Api.csproj", options => options.LaunchProfileName = "http")
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithReference(db)
    .WithReference(redis)
    .WaitFor(db)
    .WaitFor(redis)
    .WithEnvironment("SmtpSettings__Host", mailpit.GetEndpoint("smtp").Property(EndpointProperty.Host))
    .WithEnvironment("SmtpSettings__Port", mailpit.GetEndpoint("smtp").Property(EndpointProperty.Port))
    .WithEnvironment("SmtpSettings__FromEmail", "noreply@modularmonolith.local")
    .WithEnvironment("SmtpSettings__EnableSsl", "false")
    .WaitFor(mailpit);

#if (IncludePdf)
api.WithEnvironment("Pdf__Gotenberg__BaseUrl", gotenberg.GetEndpoint("http"))
    .WaitFor(gotenberg);
#endif

builder.Build().Run();
