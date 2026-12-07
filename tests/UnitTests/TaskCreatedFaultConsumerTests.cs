using MassTransit;
using Microsoft.Extensions.Logging;
using Moq;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Worker.Infrastructure.Consumers;

namespace UnitTests;

public class TaskCreatedFaultConsumerTests
{
    private static ImageTask CreateTask(string id, ImageTaskStatus status = ImageTaskStatus.Processing,
        int attempts = 3)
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
            SourceFileId = "source-file-id"
        };
    }

    private static Mock<ConsumeContext<Fault<TaskCreated>>> CreateFaultContext(TaskCreated message)
    {
        var fault = new Mock<Fault<TaskCreated>>();
        fault.SetupGet(f => f.Message).Returns(message);

        var context = new Mock<ConsumeContext<Fault<TaskCreated>>>();
        context.SetupGet(c => c.Message).Returns(fault.Object);
        context.SetupGet(c => c.CancellationToken).Returns(CancellationToken.None);
        return context;
    }

    [Test]
    public async Task Fault_MarksTaskFailed_AndPublishesTaskFailed()
    {
        var task = CreateTask(Guid.NewGuid().ToString());

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var pub = new Mock<IPublishEndpoint>();
        var logger = new Mock<ILogger<TaskCreatedFaultConsumer>>();
        var consumer = new TaskCreatedFaultConsumer(repo.Object, pub.Object, logger.Object);

        var message = new TaskCreated(Guid.Parse(task.Id), Guid.Parse(task.SessionId),
            FilterType.Negative, 0, "src");
        await consumer.Consume(CreateFaultContext(message).Object);

        repo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(t => t.Status == ImageTaskStatus.Failed),
            It.IsAny<CancellationToken>()), Times.Once);
        pub.Verify(p => p.Publish(It.IsAny<TaskFailed>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task Fault_CompletedTask_IsNoOp()
    {
        var task = CreateTask(Guid.NewGuid().ToString(), ImageTaskStatus.Completed);

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);

        var pub = new Mock<IPublishEndpoint>();
        var consumer = new TaskCreatedFaultConsumer(repo.Object, pub.Object,
            new Mock<ILogger<TaskCreatedFaultConsumer>>().Object);

        var message = new TaskCreated(Guid.Parse(task.Id), Guid.Parse(task.SessionId),
            FilterType.Negative, 0, "src");
        await consumer.Consume(CreateFaultContext(message).Object);

        repo.Verify(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()), Times.Never);
        pub.Verify(p => p.Publish(It.IsAny<TaskFailed>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}