using MassTransit;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;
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
using Worker.Infrastructure.BackgroundServices;
using Worker.Infrastructure.Consumers;
using Worker.Infrastructure.Errors;
using Worker.Infrastructure.Health;
using Worker.Infrastructure.Interfaces;
using Worker.Infrastructure.Magick;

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

var mongoConn = builder.Configuration["Mongo:ConnectionString"] ?? "mongodb://localhost:27017";
var mongoDb = builder.Configuration["Mongo:Database"] ?? "pixelqueue";

builder.Services.AddSingleton<IMongoDatabase>(_ =>
{
    var client = new MongoClient(mongoConn);
    return client.GetDatabase(mongoDb);
});

builder.Services.AddSingleton<ITaskRepository, MongoTaskRepository>();
builder.Services.AddSingleton<IFileStorage, MongoFileStorage>();
builder.Services.AddSingleton<IImageProcessor, MagickImageProcessor>();
builder.Services.AddSingleton<ErrorClassifier>();

builder.Services.AddHostedService<LeaseRecoveryService>();

var rabbitHost = builder.Configuration["RabbitMq:Host"] ?? "localhost";
var rabbitPort = int.Parse(builder.Configuration["RabbitMq:Port"] ?? "5672");
var rabbitUser = builder.Configuration["RabbitMq:Username"] ?? "guest";
var rabbitPass = builder.Configuration["RabbitMq:Password"] ?? "guest";

var retryCount = builder.Configuration.GetValue("Worker:RetryCount", 3);
var retryIntervalSeconds = builder.Configuration.GetValue("Worker:RetryIntervalSeconds", 5);

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<TaskCreatedConsumer>();
    x.AddConsumer<TaskCreatedFaultConsumer>();
    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(new Uri($"rabbitmq://{rabbitHost}:{rabbitPort}"), h =>
        {
            h.Username(rabbitUser);
            h.Password(rabbitPass);
        });
        cfg.ReceiveEndpoint("task-created", e =>
        {
            e.ConfigureConsumer<TaskCreatedConsumer>(context);
            e.UseMessageRetry(r => r.Interval(retryCount,
                TimeSpan.FromSeconds(retryIntervalSeconds)));
            e.PublishFaults = true;
            e.ConfigureDefaultErrorTransport();
        });
        cfg.ReceiveEndpoint("task-created-fault", e =>
        {
            e.ConfigureConsumer<TaskCreatedFaultConsumer>(context);
        });
    });
});

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("worker"))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation(options => options.Filter = context =>
            !context.Request.Path.StartsWithSegments("/metrics"))
        .AddSource("MassTransit")
        .AddSource("MongoDB.Driver")
        .AddOtlpExporter());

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
app.UseHttpMetrics();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false});
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "worker" }));
app.MapGet("/", () => "PixelQueue worker");
app.MapMetrics();

app.Run();