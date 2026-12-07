using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Worker.Infrastructure.Health;

public sealed class MongoHealthCheck : IHealthCheck
{
    private readonly IMongoDatabase _database;
    public MongoHealthCheck(IMongoDatabase database)
    {
        _database = database;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _database.RunCommandAsync((Command<BsonDocument>)"{ping:1}", ReadPreference.Primary, cancellationToken);
            return HealthCheckResult.Healthy("MongoDB reachable");
        } catch(Exception ex)
        {
            return HealthCheckResult.Unhealthy("MongoDB unreachable", ex);
        }
    }
}