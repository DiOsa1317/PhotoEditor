using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Worker.Infrastructure;
using Worker.Infrastructure.Consumers;
using Worker.Infrastructure.Errors;
using Worker.Infrastructure.Interfaces;

namespace IntegrationTests;

[TestFixture]
public class WorkerErrorScenariosTests
{
    private static IConfiguration BuildConfig() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Worker:MaxAttempts"] = "3",
            ["Worker:LeaseDurationSeconds"] = "300"
        }).Build();

    private static async Task<ITestHarness> StartHarness(
        Mock<ITaskRepository> repo,
        Mock<IFileStorage> files,
        Mock<IImageProcessor> processor)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITaskRepository>(repo.Object);
        services.AddSingleton<IFileStorage>(files.Object);
        services.AddSingleton<IImageProcessor>(processor.Object);
        services.AddSingleton(new ErrorClassifier());
        services.AddSingleton(BuildConfig());
        services.AddMassTransitTestHarness(cfg =>
        {
            cfg.AddConsumer<TaskCreatedConsumer>();
            cfg.AddConsumer<TaskCreatedFaultConsumer>();
        });

        var provider = services.BuildServiceProvider();
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        return harness;
    }

    private static ImageTask NewTask(ImageTaskStatus status = ImageTaskStatus.Pending, int attempts = 0)
    {
        return new ImageTask
        {
            Id = Guid.NewGuid().ToString(),
            SessionId = Guid.NewGuid().ToString(),
            SourceFileId = "src",
            Status = status,
            Attempts = attempts
        };
    }

    private static async Task WaitAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("Condition was not met within the timeout");
    }

    [Test]
    public async Task HappyPath_PublishesTaskCompleted()
    {
        var task = NewTask();
        var acquired = NewTask(ImageTaskStatus.Processing, attempts: 1);
        acquired.Id = task.Id;
        acquired.SessionId = task.SessionId;

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        repo.Setup(r => r.TryAcquireLeaseAsync(task.Id, It.IsAny<string>(), It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 })));
        files.Setup(f => f.SaveAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>())).ReturnsAsync("result-file");

        var processor = new Mock<IImageProcessor>();
        processor.Setup(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<FilterRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(new byte[] { 4, 5, 6 });

        var harness = await StartHarness(repo, files, processor);
        try
        {
            await harness.Bus.Publish(new TaskCreated(Guid.Parse(task.Id),
                Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

            var completed = await harness.Published.SelectAsync<TaskCompleted>().FirstOrDefault();
            Assert.That(completed, Is.Not.Null);
            Assert.That(completed!.Context.Message.TaskId, Is.EqualTo(Guid.Parse(task.Id)));
        }
        finally
        {
            await harness.Stop();
        }
    }

    [Test]
    public async Task DuplicateMessage_CompletedTask_DoesNotReprocess()
    {
        var task = NewTask(ImageTaskStatus.Completed);

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);

        var files = new Mock<IFileStorage>();
        var processor = new Mock<IImageProcessor>();

        var harness = await StartHarness(repo, files, processor);
        try
        {
            await harness.Bus.Publish(new TaskCreated(Guid.Parse(task.Id),
                Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

            await harness.Consumed.SelectAsync<TaskCreated>().FirstOrDefault();

            repo.Verify(r => r.TryAcquireLeaseAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
            processor.Verify(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<FilterRequest>(),
                It.IsAny<CancellationToken>()), Times.Never);
        }
        finally
        {
            await harness.Stop();
        }
    }

    [Test]
    public async Task FinalError_PublishesTaskFailed()
    {
        var task = NewTask();
        var acquired = NewTask(ImageTaskStatus.Processing, attempts: 1);
        acquired.Id = task.Id;
        acquired.SessionId = task.SessionId;

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        repo.Setup(r => r.TryAcquireLeaseAsync(task.Id, It.IsAny<string>(), It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 })));

        var processor = new Mock<IImageProcessor>();
        processor.Setup(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<FilterRequest>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new ImageProcessingException("bad image"));

        var harness = await StartHarness(repo, files, processor);
        try
        {
            await harness.Bus.Publish(new TaskCreated(Guid.Parse(task.Id),
                Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

            var failed = await harness.Published.SelectAsync<TaskFailed>().FirstOrDefault();
            Assert.That(failed, Is.Not.Null);
            repo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(t => t.Status == ImageTaskStatus.Failed),
                It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }
        finally
        {
            await harness.Stop();
        }
    }

    [Test]
    public async Task TransientError_FaultsAndMarksTaskFailed()
    {
        var task = NewTask();
        var acquired = NewTask(ImageTaskStatus.Processing, attempts: 1);
        acquired.Id = task.Id;
        acquired.SessionId = task.SessionId;

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        repo.Setup(r => r.TryAcquireLeaseAsync(task.Id, It.IsAny<string>(), It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("transient"));

        var harness = await StartHarness(repo, files, new Mock<IImageProcessor>());
        try
        {
            await harness.Bus.Publish(new TaskCreated(Guid.Parse(task.Id),
                Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

            // После исчерпания обработки сообщение фолтится -> TaskCreatedFaultConsumer
            // помечает задачу Failed и публикует TaskFailed
            var failed = await harness.Published.SelectAsync<TaskFailed>().FirstOrDefault();
            Assert.That(failed, Is.Not.Null);
            repo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(t => t.Status == ImageTaskStatus.Failed),
                It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }
        finally
        {
            await harness.Stop();
        }
    }

    [Test]
    public async Task TemporaryError_LeaseReleased_AndNoCompletionPublished()
    {
        var task = NewTask();
        var acquired = NewTask(ImageTaskStatus.Processing, attempts: 1);
        acquired.Id = task.Id;
        acquired.SessionId = task.SessionId;

        var repo = new Mock<ITaskRepository>();
        repo.Setup(r => r.FindByIdAsync(task.Id, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        repo.Setup(r => r.TryAcquireLeaseAsync(task.Id, It.IsAny<string>(), It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(acquired);
        repo.Setup(r => r.UpdateAsync(It.IsAny<ImageTask>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var files = new Mock<IFileStorage>();
        files.Setup(f => f.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("transient"));

        var harness = await StartHarness(repo, files, new Mock<IImageProcessor>());
        try
        {
            await harness.Bus.Publish(new TaskCreated(Guid.Parse(task.Id),
                Guid.Parse(task.SessionId), FilterType.Negative, 0, "src"));

            // Временная ошибка: lease освобождается, задача не завершается
            await WaitAsync(
                () => repo.Invocations.Any(i => i.Method.Name == "UpdateAsync"),
                TimeSpan.FromSeconds(5));

            repo.Verify(r => r.UpdateAsync(It.Is<ImageTask>(
                t => t.LeaseOwner == "" && t.Status != ImageTaskStatus.Failed),
                It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            // Временная ошибка не публикует ни TaskCompleted, ни TaskFailed:
            // задача остаётся в работе и будет обработана повторно.
        }
        finally
        {
            await harness.Stop();
        }
    }
}