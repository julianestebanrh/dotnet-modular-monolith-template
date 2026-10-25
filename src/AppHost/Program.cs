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

builder.AddProject<Projects.ModularMonolith_Api>("api")
    .WithReference(db)
    .WithReference(redis)
    .WaitFor(db)
    .WaitFor(redis)
    .WithEnvironment("SmtpSettings__Host", mailpit.GetEndpoint("smtp").Property(EndpointProperty.Host))
    .WithEnvironment("SmtpSettings__Port", mailpit.GetEndpoint("smtp").Property(EndpointProperty.Port))
    .WithEnvironment("SmtpSettings__FromEmail", "noreply@modularmonolith.local")
    .WithEnvironment("SmtpSettings__EnableSsl", "false")
    .WaitFor(mailpit);

builder.Build().Run();
