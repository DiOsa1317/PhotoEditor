using MassTransit;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;
using Shared.Telemetry;

namespace Worker.Infrastructure.Consumers;

public class TaskCreatedFaultConsumer : IConsumer<Fault<TaskCreated>>
{
    private readonly ITaskRepository _taskRepository;
    private readonly IPublishEndpoint _publishEndpoint;
    private readonly ILogger<TaskCreatedFaultConsumer> _logger;

    public TaskCreatedFaultConsumer(
        ITaskRepository taskRepository,
        IPublishEndpoint publishEndpoint,
        ILogger<TaskCreatedFaultConsumer> logger)
    {
        _taskRepository = taskRepository;
        _publishEndpoint = publishEndpoint;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<Fault<TaskCreated>> context)
    {
        var original = context.Message.Message;
        var taskId = original.TaskId.ToString();

        var task = await _taskRepository.FindByIdAsync(taskId, context.CancellationToken);
        if (task is null)
        {
            _logger.LogError("Poison message: task {TaskId} not found; dead-lettered", taskId);
            TaskMetrics.TaskFaulted();
            return;
        }

        if (task.Status is ImageTaskStatus.Completed or ImageTaskStatus.Failed)
            return;

        var error = context.Message.Exceptions?.FirstOrDefault()?.Message
                    ?? "Task processing failed after retries";

        task.Status = ImageTaskStatus.Failed;
        task.Error = error;
        task.LastUpdated = DateTime.UtcNow;
        task.LeaseOwner = string.Empty;
        task.LeaseUntil = default;
        await _taskRepository.UpdateAsync(task, context.CancellationToken);

        await _publishEndpoint.Publish(
            new TaskFailed(original.TaskId, original.SessionId, error),
            context.CancellationToken);

        TaskMetrics.TaskFaulted();
        _logger.LogWarning("Task {TaskId} dead-lettered after retries: {Error}", taskId, error);
    }
}