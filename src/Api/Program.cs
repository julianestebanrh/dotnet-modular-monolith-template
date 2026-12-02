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
#if (SampleEnabled)
using ModularMonolith.Modules.Certificates;
#endif
#if (IncludePdf)
using ModularMonolith.Modules.Files;
#endif
#if (ExampleModule)
using ModularMonolith.Modules.Example;
#endif
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Infrastructure.Extensions;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// 1. Logging — Serilog owns every log event. The default Microsoft providers are cleared so Serilog's own
// console sink is the only console output; writeToProviders forwards each event to the providers that remain
// registered, which is the OpenTelemetry provider added by ServiceDefaults (OTLP export when
// OTEL_EXPORTER_OTLP_ENDPOINT is set). Without it, UseSerilog silently bypasses the OpenTelemetry logger.
// Console output is human-readable in Development and compact JSON (one event per line, with @tr/@sp trace ids
// and every LogContext property such as CorrelationId) everywhere else, for log shippers.
builder.Logging.ClearProviders();
// CA1305 suppressed: Serilog Console sink applies its own locale-neutral formatting
#pragma warning disable CA1305
builder.Host.UseSerilog((context, services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithMachineName()
        .Enrich.WithEnvironmentName();

    if (context.HostingEnvironment.IsDevelopment())
        configuration.WriteTo.Console(outputTemplate:
            "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}");
    else
        configuration.WriteTo.Console(new RenderedCompactJsonFormatter());
}, writeToProviders: true);
#pragma warning restore CA1305

// 2. Aspire ServiceDefaults (OTel, health checks, resilience, service discovery)
builder.AddServiceDefaults();

// 3. Shared infrastructure (Redis cache, Outbox interceptor, Audit)
builder.Services.AddSharedInfrastructure(builder.Configuration);

// 4. Hangfire with PostgreSQL storage
builder.Services.AddHangfire(config =>
    config.UsePostgreSqlStorage(c =>
        c.UseNpgsqlConnection(builder.Configuration.GetConnectionString("appdb"))));
builder.Services.AddTerminationBudget(builder.Configuration);
builder.Services.AddStartupMigrations(builder.Configuration);
builder.Services.AddHangfireServer(TerminationBudgetExtensions.ConfigureHangfireServer);

// 5. Modules (Identity FIRST — provides ICurrentUser for all other modules)
builder.Services.AddIdentityModule(builder.Configuration);
builder.Services.AddNotificationsModule(builder.Configuration);
#if (SampleEnabled)
builder.Services.AddCertificatesModule(builder.Configuration);
#endif
#if (IncludePdf)
builder.Services.AddFilesModule(builder.Configuration);
#endif
#if (ExampleModule)
builder.Services.AddExampleModule(builder.Configuration);
#endif
builder.Services.AddAdministrationModule();

// 6. Production readiness/liveness health checks
//    REQ-PH-01: Postgres failure → 503; Redis/Hangfire failure → Degraded (200).
//    REQ-PH-02: /health/live runs only the "self" check — never fails because of deps.
//    Chained onto AddHealthChecks() from ServiceDefaults (which already registers "self" live).
builder.Services.AddProductionHealthChecks();

// 7. Cross-cutting concerns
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
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
}).AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
}).AddOpenApiWithScalar();

var app = builder.Build();

// Register Hangfire recurring jobs after the host fully starts, through this host's own manager (and therefore its
// own storage) rather than the process-wide static RecurringJob API.
app.Lifetime.ApplicationStarted.Register(() =>
{
    var recurringJobs = app.Services.GetRequiredService<IRecurringJobManager>();
    OutboxServiceExtensions.RegisterOutboxRecurringJobs(recurringJobs);
    IdentityModule.RegisterIdentityRecurringJobs(recurringJobs);
});

// Middleware pipeline — ORDER IS NON-NEGOTIABLE
// REQ-FH-01: UseForwardedHeaders MUST be the FIRST middleware so Connection.RemoteIpAddress
// is the real client IP for the rate limiter and Serilog request logging.
app.UseProductionForwardedHeaders(builder.Configuration);
// REQ-SH-01/02: UseSecurityHeaders after ForwardedHeaders and BEFORE response compression
// so error responses also carry the headers.
app.UseProductionSecurityHeaders(app.Environment);
app.UseResponseCompression();           // compresses everything below it
app.UseSerilogRequestLogging();
app.UseCorrelationId();
app.UseGlobalExceptionHandler();
app.UseHttpsRedirection();
app.UseCors(CorsExtensions.PolicyName);
app.UseAuthentication();
app.UseAuthorization();
// UseAuthAccountRateLimitKey MUST run immediately before UseRateLimiter —
// the auth-policy partition callback reads HttpContext.Items["RateLimitAccountKey"]
// synchronously and cannot read the request body itself. See
// AuthAccountRateLimitKeyMiddleware for the full contract.
app.UseAuthAccountRateLimitKey();
app.UseRateLimiter();
app.UseIdempotencyKey();

// Endpoints
app.MapProductionHealthChecks();       // /health/ready, /health/live (production readiness/liveness)

// API docs — Development ONLY (developer tooling, not ops tooling)
if (app.Environment.IsDevelopment())
{
    // Development-only tooling stays anonymous under the deny-by-default fallback policy.
    app.MapOpenApi().WithDocumentPerVersion().AllowAnonymous();  // /openapi/v1.json (one document per API version)
    app.MapScalarApiReference();                // /scalar/v1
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
