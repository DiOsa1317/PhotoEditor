using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Worker.Infrastructure.Health;

namespace UnitTests;

public class WorkerMongoHealthCheckTests
{
    [Test]
    public async Task CheckHealthAsyncMongoReachableReturnsHealthy()
    {
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.RunCommandAsync(
            It.IsAny<Command<BsonDocument>>(),
            It.IsAny<ReadPreference>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BsonDocument { { "ok", 1 } });

        var check = new MongoHealthCheck(database.Object);

        var result = await check.CheckHealthAsync(new HealthCheckContext(),
            CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(HealthStatus.Healthy));
        Assert.That(result.Description, Is.EqualTo("MongoDB reachable"));
    }

    [Test]
    public async Task CheckHealthAsyncMongoUnreachableReturnsUnhealthy()
    {
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.RunCommandAsync(
            It.IsAny<Command<BsonDocument>>(),
            It.IsAny<ReadPreference>(),
            It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Connection failed"));

        var check = new MongoHealthCheck(database.Object);

        var result = await check.CheckHealthAsync(new HealthCheckContext(),
            CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(HealthStatus.Unhealthy));
        Assert.That(result.Description, Does.Contain("MongoDB unreachable"));
    }
}
