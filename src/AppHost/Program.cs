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
