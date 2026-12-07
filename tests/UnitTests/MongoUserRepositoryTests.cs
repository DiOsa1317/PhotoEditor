using Moq;
using MongoDB.Driver;
using Shared.Domain;
using Shared.Infrastructure.Mongo;

namespace UnitTests;

public class MongoUserRepositoryTests
{
    [Test]
    public void Constructor_CreatesUniqueIndexForLogin()
    {
        var indexManager = new Mock<IMongoIndexManager<User>>();
        CreateIndexModel<User>? createdIndex = null;
        indexManager
            .Setup(manager => manager.CreateOne(
                It.IsAny<CreateIndexModel<User>>(),
                It.IsAny<CreateOneIndexOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<CreateIndexModel<User>, CreateOneIndexOptions, CancellationToken>(
                (index, _, _) => createdIndex = index)
            .Returns("ux_users_login");

        var collection = new Mock<IMongoCollection<User>>();
        collection.SetupGet(users => users.Indexes).Returns(indexManager.Object);
        var database = new Mock<IMongoDatabase>();
        database
            .Setup(db => db.GetCollection<User>("users", It.IsAny<MongoCollectionSettings>()))
            .Returns(collection.Object);

        _ = new MongoUserRepository(database.Object);

        Assert.Multiple(() =>
        {
            Assert.That(createdIndex, Is.Not.Null);
            Assert.That(createdIndex!.Options.Unique, Is.True);
            Assert.That(createdIndex.Options.Name, Is.EqualTo("ux_users_login"));
        });
    }
}
