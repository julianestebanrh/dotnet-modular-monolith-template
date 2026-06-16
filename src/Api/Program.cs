using Asp.Versioning;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.FeatureManagement;
using ModularMonolith.Api.Authorization;
using ModularMonolith.Api.Extensions;
using ModularMonolith.Api.Infrastructure;
using ModularMonolith.Api.Middleware;
using ModularMonolith.Modules.Administration;
using ModularMonolith.Modules.Identity;
using ModularMonolith.Modules.Notifications;
#if (ExampleModule)
using ModularMonolith.Modules.Example;
#endif
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Infrastructure.Extensions;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// 1. Serilog — configure early so startup logs are captured
// CA1305 suppressed: Serilog Console sink applies its own locale-neutral formatting
#pragma warning disable CA1305
builder.Host.UseSerilog((context, services, configuration) =>
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithMachineName()
        .Enrich.WithEnvironmentName()
        .WriteTo.Console(outputTemplate:
            "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}"));
#pragma warning restore CA1305

// 2. Aspire ServiceDefaults (OTel, health checks, resilience, service discovery)
builder.AddServiceDefaults();

// 3. Shared infrastructure (Redis cache, Outbox interceptor, Audit)
builder.Services.AddSharedInfrastructure(builder.Configuration);

// 4. Hangfire with PostgreSQL storage
builder.Services.AddHangfire(config =>
    config.UsePostgreSqlStorage(c =>
        c.UseNpgsqlConnection(builder.Configuration.GetConnectionString("appdb"))));
builder.Services.AddHangfireServer();

// 5. Modules (Identity FIRST — provides ICurrentUser for all other modules)
builder.Services.AddIdentityModule(builder.Configuration);
builder.Services.AddNotificationsModule(builder.Configuration);
#if (ExampleModule)
builder.Services.AddExampleModule(builder.Configuration);
#endif
builder.Services.AddAdministrationModule();

// 6. Cross-cutting concerns
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;          // safe for API-only responses (no mixed content)
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
    [
        "application/json",
        "application/problem+json"
    ]);
});
builder.Services.AddCorsWithPolicy(builder.Configuration);
builder.Services.AddAuthorizationWithPermissions();
builder.Services.AddFeatureManagement();
builder.Services.AddRateLimiting(builder.Configuration);
builder.Services.AddOpenApiWithScalar();
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
}).AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});

var app = builder.Build();

// Register Hangfire recurring jobs after the host fully starts so JobStorage.Current is initialized
app.Lifetime.ApplicationStarted.Register(OutboxServiceExtensions.RegisterOutboxRecurringJobs);
#if (Saga)
app.Lifetime.ApplicationStarted.Register(SagaServiceExtensions.RegisterSagaRecurringJobs);
#endif

// Middleware pipeline — ORDER IS NON-NEGOTIABLE
app.UseResponseCompression();           // must be first — compresses everything below it
app.UseSerilogRequestLogging();
app.UseCorrelationId();
app.UseGlobalExceptionHandler();
app.UseHttpsRedirection();
app.UseCors(CorsExtensions.PolicyName);
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseIdempotencyKey();

// Endpoints
app.MapDefaultEndpoints();       // /health, /alive (from Aspire ServiceDefaults)

// API docs — Development ONLY (developer tooling, not ops tooling)
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();                 // /openapi/v1.json
    app.MapScalarApiReference();      // /scalar/v1
}

// Hangfire dashboard — all environments, protected by role-based filter
app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new HangfireRoleAuthorizationFilter(Roles.Admin)]
});

app.MapEndpoints();              // All IEndpoint implementations from all modules

// Apply EF Core migrations and seed reference data
await app.MigrateAndSeedAsync();

await app.RunAsync();
