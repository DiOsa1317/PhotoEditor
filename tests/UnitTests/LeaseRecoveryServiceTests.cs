using System.Reflection;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Worker.Infrastructure.BackgroundServices;

namespace UnitTests;

public class LeaseRecoveryServiceTests
{
    [Test]
    public async Task ExecuteAsync_ProcessesStuckTasks_AndPublishesTaskCreated()
    {
        var taskId = Guid.NewGuid();
        var stuckTask = new ImageTask
        {
            Id = taskId.ToString(),
            SessionId = Guid.NewGuid().ToString(),
            Filter = FilterType.Negative,
            BlurRadius = 0,
            SourceFileId = "source-1",
            Status = ImageTaskStatus.Processing,
            LeaseUntil = DateTime.UtcNow.AddSeconds(-10)
        };

        var taskRepo = new Mock<ITaskRepository>();
        taskRepo.Setup(r => r.GetStuckTasksAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ImageTask> { stuckTask });
        taskRepo.Setup(r => r.TryReclaimStuckTaskAsync(taskId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stuckTask);

        var bus = new Mock<IBusControl>();
        bus.Setup(b => b.Publish(It.IsAny<TaskCreated>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:LeaseRecoveryIntervalSeconds"] = "1"
            })
            .Build();

        var service = new LeaseRecoveryService(taskRepo.Object, bus.Object, config, NullLogger<LeaseRecoveryService>.Instance);

        var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));

        var method = typeof(BackgroundService).GetMethod("ExecuteAsync",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)method.Invoke(service, new object[] { cts.Token })!;
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // Expected when cancellation token is cancelled during Delay
        }

        taskRepo.Verify(r => r.GetStuckTasksAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        taskRepo.Verify(r => r.TryReclaimStuckTaskAsync(taskId.ToString(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        bus.Verify(b => b.Publish(It.Is<TaskCreated>(m => m.TaskId == taskId),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Test]
    public async Task ExecuteAsync_CancellationTokenCancelled_ExitsLoop()
    {
        var taskRepo = new Mock<ITaskRepository>();
        taskRepo.Setup(r => r.GetStuckTasksAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ImageTask>());

        var bus = new Mock<IBusControl>();
        bus.Setup(b => b.Publish(It.IsAny<TaskCreated>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:LeaseRecoveryIntervalSeconds"] = "1"
            })
            .Build();

        var service = new LeaseRecoveryService(taskRepo.Object, bus.Object, config, NullLogger<LeaseRecoveryService>.Instance);

        var cts = new CancellationTokenSource();
        cts.Cancel();

        var method = typeof(BackgroundService).GetMethod("ExecuteAsync",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)method.Invoke(service, new object[] { cts.Token })!;
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // Expected when cancellation token is cancelled before first iteration
        }

        taskRepo.Verify(r => r.GetStuckTasksAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
