using MassTransit;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Driver;
using Notifications;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prometheus;
using Elastic.Ingest.Elasticsearch;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Mongo;

var builder = WebApplication.CreateBuilder(args);

var elasticsearchUrl = builder.Configuration["Elasticsearch:Url"];

builder.Host.UseSerilog((_, cfg) =>
{
    cfg.MinimumLevel.Override(
        "Microsoft.AspNetCore.Hosting.Diagnostics",
        LogEventLevel.Warning);
    cfg.MinimumLevel.Override(
        "Microsoft.AspNetCore.Routing.EndpointMiddleware",
        LogEventLevel.Warning);

    var loggerConfiguration = cfg
        .Enrich.FromLogContext()
        .WriteTo.Console(new CompactJsonFormatter());

    if (Uri.TryCreate(elasticsearchUrl, UriKind.Absolute, out var elasticsearchUri))
    {
        loggerConfiguration.WriteTo.Elasticsearch(new[] { elasticsearchUri }, options =>
        {
            options.DataStream = new DataStreamName("logs", "pixelqueue", "local");
            options.BootstrapMethod = BootstrapMethod.Silent;
        });
    }
});

var mongoClient = new MongoClient(builder.Configuration["Mongo:ConnectionString"] ?? "mongodb://localhost:27017");
var mongoDatabase = mongoClient.GetDatabase(builder.Configuration["Mongo:Database"] ?? "pixelqueue");

builder.Services.AddSingleton(mongoDatabase);
builder.Services.AddSingleton<ISessionRepository, MongoSessionRepository>();

builder.Services.AddSignalR();
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("signalr"))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation(options => options.Filter = context =>
            !context.Request.Path.StartsWithSegments("/metrics") &&
            !context.Request.Path.StartsWithSegments("/health"))
        .AddSource("MassTransit")
        .AddOtlpExporter());

builder.Services.AddHealthChecks();

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<TaskCompletedConsumer>();
    x.AddConsumer<TaskFailedConsumer>();
    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(builder.Configuration["RabbitMq:Host"] ?? "localhost", host =>
        {
            host.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
            host.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
        });
        cfg.ConfigureEndpoints(context);
    });
});

var app = builder.Build();

app.UseSerilogRequestLogging(options =>
{
    options.GetLevel = (context, _, exception) =>
    {
        if (context.Request.Path.StartsWithSegments("/metrics"))
            return LogEventLevel.Verbose;

        if (exception != null || context.Response.StatusCode >= 500)
            return LogEventLevel.Error;

        return LogEventLevel.Information;
    };
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseHttpMetrics();

app.MapHub<NotificationsHub>("/hubs/notifications");
app.MapGet("/config", () => new { apiUrl = builder.Configuration["Api:BaseUrl"] ?? "http://localhost:5064" });
app.MapMetrics();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResultStatusCodes = { [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable }
});

app.Run();