using System.Diagnostics;
using MassTransit;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Shared.Telemetry;
using Worker.Infrastructure.Errors;
using Worker.Infrastructure.Interfaces;

namespace Worker.Infrastructure.Consumers;

public class TaskCreatedConsumer : IConsumer<TaskCreated>
{
    private readonly IFileStorage _fileStorage;
    private readonly IImageProcessor _imageProcessor;
    private readonly IPublishEndpoint _publishEndpoint;
    private readonly ITaskRepository _taskRepository;
    private readonly ErrorClassifier  _errorClassifier;
    private readonly TimeSpan _leaseDuration;

    public TaskCreatedConsumer(
        ITaskRepository taskRepository,
        IFileStorage fileStorage,
        IImageProcessor imageProcessor,
        IPublishEndpoint publishEndpoint,
        ErrorClassifier errorClassifier,
        IConfiguration config)
    {
        _taskRepository = taskRepository;
        _fileStorage = fileStorage;
        _imageProcessor = imageProcessor;
        _publishEndpoint = publishEndpoint;
        _errorClassifier = errorClassifier;
        _leaseDuration = TimeSpan.FromSeconds(config.GetValue("Worker:LeaseDurationSeconds", 300));
    }

    public async Task Consume(ConsumeContext<TaskCreated> context)
    {
        var message = context.Message;
        var taskId = message.TaskId.ToString();
        var existing = await _taskRepository.FindByIdAsync(taskId, context.CancellationToken);
        if (existing == null) 
            throw new InvalidOperationException($"Task with id {taskId} not found");

        if (existing.Status is ImageTaskStatus.Completed or ImageTaskStatus.Failed)
            return;

        var owner = Guid.NewGuid().ToString();
        var leaseUntil = DateTime.UtcNow.Add(_leaseDuration);
        var task = await _taskRepository.TryAcquireLeaseAsync(taskId, owner, leaseUntil, context.CancellationToken);
        if (task == null)
            return;

        TaskMetrics.TaskReceived();
        TaskMetrics.TaskWaiting((DateTime.UtcNow - task.CreatedAt).TotalSeconds);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            await using var sourceStream = await _fileStorage.GetAsync(task.SourceFileId, context.CancellationToken);
            using var memoryStream = new MemoryStream();
            await sourceStream.CopyToAsync(memoryStream, context.CancellationToken);
            memoryStream.Position = 0;

            var resultBytes = await _imageProcessor.ProcessAsync(
                memoryStream.ToArray(),
                new FilterRequest(task.Filter, task.BlurRadius),
                context.CancellationToken);

            using var resultStream = new MemoryStream(resultBytes);
            var resultFileId = await _fileStorage.SaveAsync(resultStream,
                $"{task.Id}_{task.Filter}.png", "image/png", context.CancellationToken);

            task.Status = ImageTaskStatus.Completed;
            task.ResultFileId = resultFileId;
            task.LastUpdated = DateTime.UtcNow;
            task.LeaseOwner = string.Empty;
            task.LeaseUntil = default;
            await _taskRepository.UpdateAsync(task, context.CancellationToken);

            await _publishEndpoint.Publish(new TaskCompleted(Guid.Parse(task.Id),
                    Guid.Parse(task.SessionId), task.ResultFileId),
                context.CancellationToken);

            stopwatch.Stop();
            TaskMetrics.TaskCompleted(stopwatch.Elapsed.TotalSeconds);
        }
        catch (Exception ex) when (_errorClassifier.IsFinal(ex))
        {
            task.Status = ImageTaskStatus.Failed;
            task.Error = ex.Message;
            task.LastUpdated = DateTime.UtcNow;
            task.LeaseOwner = string.Empty;
            task.LeaseUntil = default;
            await _taskRepository.UpdateAsync(task, context.CancellationToken);
            await _publishEndpoint.Publish(new TaskFailed(Guid.Parse(task.Id),
                Guid.Parse(task.SessionId), ex.Message), context.CancellationToken);

            TaskMetrics.TaskFailed();
        }
        catch (Exception)
        {
            task.LeaseOwner = string.Empty;
            task.LeaseUntil = default;
            task.LastUpdated = DateTime.UtcNow;
            await _taskRepository.UpdateAsync(task, context.CancellationToken);
            TaskMetrics.TaskRetry();
            throw;
        }
    }
}