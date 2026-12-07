using MassTransit;
using Shared.Contracts;
using Shared.Domain;
using Shared.Infrastructure.Interfaces;

namespace Worker.Infrastructure.BackgroundServices;

public class LeaseRecoveryService : BackgroundService
{
    private readonly ITaskRepository _taskRepository;
    private readonly IBusControl _bus;
    private readonly ILogger<LeaseRecoveryService> _logger;
    private readonly TimeSpan _interval;

    public LeaseRecoveryService(
        ITaskRepository taskRepository,
        IBusControl bus,
        IConfiguration config,
        ILogger<LeaseRecoveryService> logger)
    {
        _taskRepository = taskRepository;
        _bus = bus;
        _logger = logger;
        _interval = TimeSpan.FromSeconds(config.GetValue("Worker:LeaseRecoveryIntervalSeconds", 30));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var stuckTasks = await _taskRepository.GetStuckTasksAsync(stoppingToken);
                foreach (var task in stuckTasks)
                {
                    var reclaimed = await _taskRepository.TryReclaimStuckTaskAsync(task.Id, stoppingToken);
                    if (reclaimed is null) continue;

                    await _bus.Publish(
                        new TaskCreated(
                            Guid.Parse(reclaimed.Id),
                            Guid.Parse(reclaimed.SessionId),
                            reclaimed.Filter,
                            reclaimed.BlurRadius,
                            reclaimed.SourceFileId),
                        stoppingToken);
                    
                    _logger.LogInformation("Requeued stuck task {TaskId}", reclaimed.Id);
                }
            } catch (Exception ex)
            {
                _logger.LogError(ex, "Lease recovery failed");
            }

            await Task.Delay(_interval, stoppingToken);
        }
    }
}