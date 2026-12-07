using MassTransit;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using WebApi.Controllers;

namespace UnitTests;

public class TaskAuthorizationTests
{
    private Mock<ITaskRepository> _taskRepository = null!;
    private Mock<IFileStorage> _fileStorage = null!;
    private Mock<ISessionRepository> _sessionRepository = null!;
    private TasksController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _taskRepository = new Mock<ITaskRepository>();
        _fileStorage = new Mock<IFileStorage>();
        _sessionRepository = new Mock<ISessionRepository>();
        _controller = new TasksController(
            _taskRepository.Object,
            _fileStorage.Object,
            Mock.Of<IPublishEndpoint>(),
            _sessionRepository.Object);
    }

    [Test]
    public async Task Get_ReturnsUnauthorized_WhenBearerTokenIsMissing()
    {
        var result = await _controller.Get("task-id");

        Assert.That(result.Result, Is.InstanceOf<UnauthorizedObjectResult>());
        _taskRepository.Verify(
            repository => repository.FindByIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task Get_ReturnsTask_WhenTaskBelongsToAuthenticatedUser()
    {
        const string sessionId = "owner-session";
        var user = new User("owner", "owner-id", "hash", DateTime.UtcNow);
        var task = CreateTask(user.Id);
        _sessionRepository.Setup(repository => repository.GetUserBySessionId(sessionId)).Returns(user);
        _taskRepository
            .Setup(repository => repository.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);

        var result = await _controller.Get(task.Id, $"Bearer {sessionId}");

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public async Task Get_ReturnsNotFound_WhenTaskBelongsToAnotherUser()
    {
        const string sessionId = "requester-session";
        var user = new User("requester", "requester-id", "hash", DateTime.UtcNow);
        var task = CreateTask("another-user-id");
        _sessionRepository.Setup(repository => repository.GetUserBySessionId(sessionId)).Returns(user);
        _taskRepository
            .Setup(repository => repository.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);

        var result = await _controller.Get(task.Id, $"Bearer {sessionId}");

        Assert.That(result.Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public async Task GetResult_ReturnsNotFound_AndDoesNotDownload_WhenTaskBelongsToAnotherUser()
    {
        const string sessionId = "requester-session";
        var user = new User("requester", "requester-id", "hash", DateTime.UtcNow);
        var task = CreateTask("another-user-id");
        task.Status = ImageTaskStatus.Completed;
        task.ResultFileId = "result-file";
        _sessionRepository.Setup(repository => repository.GetUserBySessionId(sessionId)).Returns(user);
        _taskRepository
            .Setup(repository => repository.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);

        var result = await _controller.GetResult(task.Id, $"Bearer {sessionId}");

        Assert.That(result, Is.InstanceOf<NotFoundObjectResult>());
        _fileStorage.Verify(
            storage => storage.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task GetResult_AllowsAuthenticatedOwnerWithDifferentSessionId()
    {
        const string currentSessionId = "current-session";
        var user = new User("owner", "owner-id", "hash", DateTime.UtcNow);
        var task = CreateTask(user.Id);
        task.SessionId = "previous-session";
        task.Status = ImageTaskStatus.Completed;
        task.ResultFileId = "result-file";
        _sessionRepository.Setup(repository => repository.GetUserBySessionId(currentSessionId)).Returns(user);
        _taskRepository
            .Setup(repository => repository.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        _fileStorage
            .Setup(storage => storage.GetAsync(task.ResultFileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream());

        var result = await _controller.GetResult(task.Id, $"Bearer {currentSessionId}");

        Assert.That(result, Is.InstanceOf<FileStreamResult>());
    }

    [Test]
    public async Task GetResult_AllowsAnonymousOwnerUsingTaskSessionId()
    {
        const string sessionId = "anonymous-session";
        var task = CreateTask("anonymous-user-id");
        task.SessionId = sessionId;
        task.Status = ImageTaskStatus.Completed;
        task.ResultFileId = "result-file";
        _taskRepository
            .Setup(repository => repository.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        _fileStorage
            .Setup(storage => storage.GetAsync(task.ResultFileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream());

        var result = await _controller.GetResult(task.Id, $"Bearer {sessionId}");

        Assert.That(result, Is.InstanceOf<FileStreamResult>());
        _fileStorage.Verify(
            storage => storage.GetAsync(task.ResultFileId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static ImageTask CreateTask(string userId) => new()
    {
        Id = Guid.NewGuid().ToString(),
        UserId = userId,
        SessionId = "task-session"
    };
}
