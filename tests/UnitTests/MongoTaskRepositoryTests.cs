using Moq;
using MongoDB.Driver;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Mongo;

namespace UnitTests;

public class MongoTaskRepositoryTests
{
    [Test]
    public void Constructor_SetsTasksCollection()
    {
        var database = new Mock<IMongoDatabase>();
        var collection = new Mock<IMongoCollection<ImageTask>>();
        database.Setup(db => db.GetCollection<ImageTask>("tasks", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        var repo = new MongoTaskRepository(database.Object);

        Assert.That(repo, Is.Not.Null);
    }

    [Test]
    public async Task InsertAsync_CallsInsertOneOnCollection()
    {
        var task = new ImageTask { Id = "task-1", Filter = FilterType.Negative };

        var collection = new Mock<IMongoCollection<ImageTask>>();
        collection.Setup(c => c.InsertOneAsync(task, It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var database = new Mock<IMongoDatabase>();
        database.Setup(db => db.GetCollection<ImageTask>("tasks", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        var repo = new MongoTaskRepository(database.Object);
        var result = await repo.InsertAsync(task);

        collection.Verify(c => c.InsertOneAsync(task, It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.That(result, Is.EqualTo(task));
    }

    [Test]
    public async Task UpdateAsync_CallsReplaceOneOnCollection()
    {
        var task = new ImageTask { Id = "task-1" };

        var collection = new Mock<IMongoCollection<ImageTask>>();
        collection.Setup(c => c.ReplaceOneAsync(
            It.IsAny<FilterDefinition<ImageTask>>(),
            task,
            It.IsAny<ReplaceOptions>(),
            It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(Mock.Of<ReplaceOneResult>()));
        var database = new Mock<IMongoDatabase>();
        database.Setup(db => db.GetCollection<ImageTask>("tasks", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        var repo = new MongoTaskRepository(database.Object);
        await repo.UpdateAsync(task);

        collection.Verify(c => c.ReplaceOneAsync(
            It.IsAny<FilterDefinition<ImageTask>>(),
            task,
            It.IsAny<ReplaceOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task DeleteAsync_CallsDeleteOneOnCollection()
    {
        var collection = new Mock<IMongoCollection<ImageTask>>();
        collection.Setup(c => c.DeleteOneAsync(
            It.IsAny<FilterDefinition<ImageTask>>(),
            It.IsAny<DeleteOptions>(),
            It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(Mock.Of<DeleteResult>()));
        var database = new Mock<IMongoDatabase>();
        database.Setup(db => db.GetCollection<ImageTask>("tasks", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        var repo = new MongoTaskRepository(database.Object);
        await repo.DeleteAsync("task-1");

        collection.Verify(c => c.DeleteOneAsync(
            It.IsAny<FilterDefinition<ImageTask>>(),
            It.IsAny<DeleteOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task TryAcquireLeaseAsync_CallsFindOneAndUpdateOnCollection()
    {
        var task = new ImageTask { Id = "task-1" };

        var collection = new Mock<IMongoCollection<ImageTask>>();
        collection.Setup(c => c.FindOneAndUpdateAsync(
            It.IsAny<FilterDefinition<ImageTask>>(),
            It.IsAny<UpdateDefinition<ImageTask>>(),
            It.IsAny<FindOneAndUpdateOptions<ImageTask>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        var database = new Mock<IMongoDatabase>();
        database.Setup(db => db.GetCollection<ImageTask>("tasks", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        var repo = new MongoTaskRepository(database.Object);
        var result = await repo.TryAcquireLeaseAsync("task-1", "owner-1", DateTime.UtcNow.AddHours(1));

        Assert.That(result, Is.EqualTo(task));
    }

    [Test]
    public async Task TryReclaimStuckTaskAsync_CallsFindOneAndUpdateOnCollection()
    {
        var task = new ImageTask { Id = "task-1" };

        var collection = new Mock<IMongoCollection<ImageTask>>();
        collection.Setup(c => c.FindOneAndUpdateAsync(
            It.IsAny<FilterDefinition<ImageTask>>(),
            It.IsAny<UpdateDefinition<ImageTask>>(),
            It.IsAny<FindOneAndUpdateOptions<ImageTask>>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        var database = new Mock<IMongoDatabase>();
        database.Setup(db => db.GetCollection<ImageTask>("tasks", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        var repo = new MongoTaskRepository(database.Object);
        var result = await repo.TryReclaimStuckTaskAsync("task-1");

        Assert.That(result, Is.EqualTo(task));
    }
}
