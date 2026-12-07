using MassTransit;
using Microsoft.Extensions.Configuration;
using Moq;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Worker.Infrastructure;
using Worker.Infrastructure.Consumers;
using Worker.Infrastructure.Errors;
using Worker.Infrastructure.Interfaces;

namespace UnitTests;

public class TaskCreatedConsumerTests
{
    private static TaskCreatedConsumer CreateConsumer(
        Mock<ITaskRepository> repo, Mock<IFileStorage> files,
        Mock<IImageProcessor> processor, Mock<IPublishEndpoint> publishEndpoint)
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:LeaseDurationSeconds"] = "300"
            })
            .Build();

        return new TaskCreatedConsumer(repo.Object, files.Object, processor.Object, publishEndpoint.Object,
            new ErrorClassifier(), cfg);
    }

    private static ImageTask CreateTask(string id, ImageTaskStatus status = ImageTaskStatus.Pending, int attempts = 0)
    {
        return new ImageTask
        {
            Id = id,
            UserId = Guid.NewGuid().ToString(),
            SessionId = Guid.NewGuid().ToString(),
            Filter = FilterType.Negative,
            BlurRadius = 0,
            Status = status,
            Attempts = attempts,
            SourceFileId = "source-file-id",
            LeaseUntil = DateTime.UtcNow.AddMinutes(5)
        };
    }

    private static Mock<ConsumeContext<TaskCreated>> CreateContext(TaskCreated message)
    {
        var context = new Mock<ConsumeContext<TaskCreated>>();
        context.SetupGet(c => c.Message).Returns(message);
        context.SetupGet(c => c.CancellationToken).Returns(CancellationToken.None);
        return context;
    }

    private static void SetupAcquire(Mock<ITaskRepository> repo, ImageTask acquired)
    {
        repo.Setup(r => r.TryAcquireLeaseAsync(acquired.Id, It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(acquired);
    }

    [Test]
    public async Task ProcessPendingTask_SetsCompleted()
    {
        var task = CreateTask(Guid.NewGuid().ToString());
        var acquired = CreateTask(task.Id, ImageTaskStatus.Processing, attempts: 1);

        var taskRepo = new Mock<ITaskRepository>();
        taskRepo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        SetupAcquire(taskRepo, acquired);
        taskRepo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var fileStorage = new Mock<IFileStorage>();
        fileStorage.Setup(s => s.GetAsync(task.SourceFileId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Stream>(new MemoryStream(
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sample.jpg")))));

        var processor = new Mock<IImageProcessor>();
        processor.Setup(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<FilterRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new byte[] { 1, 2, 3 });

        var publishEndpoint = new Mock<IPublishEndpoint>();
        var consumer = CreateConsumer(taskRepo, fileStorage, processor, publishEndpoint);

        var context = CreateContext(new TaskCreated(Guid.Parse(task.Id),
            Guid.Parse(task.SessionId), task.Filter, task.BlurRadius, task.SourceFileId));

        await consumer.Consume(context.Object);

        taskRepo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(t =>
            t.Status == ImageTaskStatus.Completed), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        publishEndpoint.Verify(p => p.Publish(It.IsAny<TaskCompleted>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task CompletedTask_IsIdempotent()
    {
        var task = CreateTask(Guid.NewGuid().ToString(), ImageTaskStatus.Completed);
        var taskRepo = new Mock<ITaskRepository>();
        taskRepo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);

        var consumer = CreateConsumer(taskRepo, new Mock<IFileStorage>(),
            new Mock<IImageProcessor>(), new Mock<IPublishEndpoint>());

        var context = CreateContext(new TaskCreated(Guid.Parse(task.Id), Guid.Parse(task.SessionId),
            FilterType.Negative, 0, "source"));

        await consumer.Consume(context.Object);

        taskRepo.Verify(r => r.UpdateAsync(It.IsAny<ImageTask>(),
            It.IsAny<CancellationToken>()), Times.Never);
        taskRepo.Verify(r => r.TryAcquireLeaseAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task TemporaryError_IsRethrown_AndLeaseReleased()
    {
        var task = CreateTask(Guid.NewGuid().ToString());
        var acquired = CreateTask(task.Id, ImageTaskStatus.Processing, attempts: 1);

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        SetupAcquire(repo, acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("mongo down"));

        var consumer = CreateConsumer(repo, files, new Mock<IImageProcessor>(), new Mock<IPublishEndpoint>());
        var context = CreateContext(new TaskCreated(Guid.Parse(task.Id),
            Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

        Assert.ThrowsAsync<IOException>(async () => await consumer.Consume(context.Object));
        await Task.CompletedTask;

        repo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(
            t => t.LeaseOwner == "" && t.Status != ImageTaskStatus.Failed),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task FinalError_SetsFailed_WithoutRetry()
    {
        var task = CreateTask(Guid.NewGuid().ToString());
        var acquired = CreateTask(task.Id, ImageTaskStatus.Processing, attempts: 1);

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        SetupAcquire(repo, acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 })));

        var processor = new Mock<IImageProcessor>();
        processor.Setup(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<FilterRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ImageProcessingException("bad image"));

        var pub = new Mock<IPublishEndpoint>();
        var consumer = CreateConsumer(repo, files, processor, pub);
        var ctx = CreateContext(new TaskCreated(
            Guid.Parse(task.Id),
            Guid.Parse(task.SessionId),
            FilterType.Negative, 0, "src"));

        await consumer.Consume(ctx.Object);

        repo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(t => t.Status == ImageTaskStatus.Failed),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        pub.Verify(p => p.Publish(It.IsAny<TaskFailed>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ExpiredLease_IncrementsAttemptsExactlyOnce()
    {
        var task = CreateTask(Guid.NewGuid().ToString());
        var acquired = CreateTask(task.Id, ImageTaskStatus.Processing, attempts: 2);

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        SetupAcquire(repo, acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Stream>(new MemoryStream(
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sample.jpg")))));

        var processor = new Mock<IImageProcessor>();
        processor.Setup(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<FilterRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new byte[] { 1 });

        var consumer = CreateConsumer(repo, files, processor, new Mock<IPublishEndpoint>());
        var ctx = CreateContext(new TaskCreated(Guid.Parse(task.Id),
            Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

        await consumer.Consume(ctx.Object);

        Assert.That(acquired.Attempts, Is.EqualTo(2));
    }

    [Test]
    public async Task LeaseNotAcquired_IsNoOp()
    {
        var task = CreateTask(Guid.NewGuid().ToString());
        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(task);
        repo.Setup(r => r.TryAcquireLeaseAsync(task.Id, It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ImageTask?)null);

        var consumer = CreateConsumer(repo, new Mock<IFileStorage>(),
            new Mock<IImageProcessor>(), new Mock<IPublishEndpoint>());
        var ctx = CreateContext(new TaskCreated(Guid.Parse(task.Id),
            Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

        await consumer.Consume(ctx.Object);

        repo.Verify(r => r.UpdateAsync(It.IsAny<ImageTask>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void ErrorClassifier_SplitsTransientAndFinal()
    {
        var classifier = new ErrorClassifier();

        Assert.That(classifier.IsFinal(new ImageProcessingException("bad")), Is.True);
        Assert.That(classifier.IsFinal(new FormatException()), Is.True);
        Assert.That(classifier.IsFinal(new ArgumentException()), Is.True);
        Assert.That(classifier.IsTransient(new IOException("io")), Is.True);
        Assert.That(classifier.IsTransient(new InvalidOperationException()), Is.True);
    }
}