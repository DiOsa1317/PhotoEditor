using MassTransit;
using MongoDB.Driver;
using Microsoft.AspNetCore.Identity;
using Microsoft.OpenApi.Models;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prometheus;
using Elastic.Ingest.Elasticsearch;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Mongo;
using WebApi;
using WebApi.HealthChecks;
using LogContext = Serilog.Context.LogContext;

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

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddControllers();
var allowedOrigins = builder.Configuration["Cors:Origins"]?
                         .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     ?? new[] { "http://localhost:5228" };
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()));
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Session", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "SessionId",
        Description = "Введите SessionId, полученный при входе в систему."
    });
    options.OperationFilter<SessionSecurityOperationFilter>();
});

var mongoClient = new MongoClient(builder.Configuration["Mongo:ConnectionString"] ?? "mongodb://localhost:27017");
var mongoDatabase = mongoClient.GetDatabase(builder.Configuration["Mongo:Database"] ?? "pixelqueue");


builder.Services.AddSingleton(mongoDatabase);
builder.Services
    .AddHealthChecks()
    .AddCheck<MongoHealthCheck>(
        "mongodb",
        tags: ["ready"],
        timeout: TimeSpan.FromSeconds(5));
builder.Services.AddSingleton<ITaskRepository, MongoTaskRepository>();
builder.Services.AddSingleton<IFileStorage, MongoFileStorage>();
builder.Services.AddMassTransit(x =>
{
    x.ConfigureHealthCheckOptions(options =>
    {
        options.Name = "rabbitmq";
        options.Tags.Add("ready");
    });
    x.UsingRabbitMq((_, cfg) =>
    {
        cfg.Host(builder.Configuration["RabbitMq:Host"] ?? "localhost", host =>
        {
            host.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
            host.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
        });
    });
});

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("webapi"))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation(options => options.Filter = context =>
            !context.Request.Path.StartsWithSegments("/metrics") &&
            !context.Request.Path.StartsWithSegments("/swagger"))
        .AddSource("MassTransit")
        .AddSource("MongoDB.Driver")
        .AddOtlpExporter());

builder.Services.AddSingleton<IUserRepository, MongoUserRepository>();
builder.Services.AddSingleton<ISessionRepository, MongoSessionRepository>();
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers["X-Correlation-Id"].FirstOrDefault()
                        ?? Guid.NewGuid().ToString();
    context.Response.Headers["X-Correlation-Id"] = correlationId;
    using (LogContext.PushProperty("CorrelationId", correlationId))
    {
        await next();
    }
});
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

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseCors();
app.UseHttpMetrics();


app.MapControllers();
// app.MapControllerRoute(
//     name : "default",
//     pattern : "{}"
// );
app.UseAuthorization();

app.MapMetrics();

app.Run();

public partial class Program { }