using MassTransit;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Worker.Infrastructure.Health;

public sealed class RabbitMqHealthCheck : IHealthCheck
{
    private readonly IBusControl _bus;

    public RabbitMqHealthCheck(IBusControl bus)
    {
        _bus = bus;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = _bus.CheckHealth();
            return result.Status == BusHealthStatus.Healthy
                ? Task.FromResult(HealthCheckResult.Healthy("RabbitMQ connected"))
                : Task.FromResult(HealthCheckResult.Unhealthy(
                    string.IsNullOrWhiteSpace(result.Description)
                        ? "RabbitMQ unhealthy"
                        : result.Description));
        }
        catch (Exception ex)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("RabbitMQ unreachable", ex));
        }
    }
}