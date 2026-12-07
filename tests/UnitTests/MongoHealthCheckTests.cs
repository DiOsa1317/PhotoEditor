using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using WebApi.HealthChecks;

namespace UnitTests;

public class MongoHealthCheckTests
{
    [Test]
    public async Task CheckHealthAsync_ReturnsHealthy_WhenPingSucceeds()
    {
        var database = new Mock<IMongoDatabase>();
        database
            .Setup(db => db.RunCommandAsync(
                It.IsAny<Command<BsonDocument>>(),
                It.IsAny<ReadPreference>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BsonDocument());
        var healthCheck = new MongoHealthCheck(database.Object);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.That(result.Status, Is.EqualTo(HealthStatus.Healthy));
    }

    [Test]
    public async Task CheckHealthAsync_ReturnsUnhealthy_WhenPingTimesOut()
    {
        var database = new Mock<IMongoDatabase>();
        database
            .Setup(db => db.RunCommandAsync(
                It.IsAny<Command<BsonDocument>>(),
                It.IsAny<ReadPreference>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("MongoDB did not respond."));
        var healthCheck = new MongoHealthCheck(database.Object);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.That(result.Status, Is.EqualTo(HealthStatus.Unhealthy));
    }
}
