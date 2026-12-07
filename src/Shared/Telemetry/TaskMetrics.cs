using Prometheus;

namespace Shared.Telemetry;

public static class TaskMetrics
{
    private static readonly Gauge Pending = Metrics.CreateGauge(
        "tasks_pending_total",
        "Number of tasks that are waiting or being processed");

    private static readonly Counter Failed = Metrics.CreateCounter(
        "tasks_failed_total",
        "Total number of failed tasks");
    
    private static readonly Counter Retries = Metrics.CreateCounter(
        "tasks_retry_total", "Total number of task redeliveries/retries");

    private static readonly Histogram Duration = Metrics.CreateHistogram(
        "job_duration_seconds",
        "Task processing time in seconds",
        new HistogramConfiguration
        {
            Buckets = Histogram.ExponentialBuckets(0.05, 2, 10)
        });
    
    private static readonly Histogram WaitDuration = Metrics.CreateHistogram(
        "task_wait_duration_seconds", "Time spent waiting before processing started",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(0.1, 2, 10) });

    public static void TaskReceived()
    {
        Pending.Inc();
    }
    
    public static void TaskWaiting(double seconds) => WaitDuration.Observe(seconds);

    public static void TaskCompleted(double seconds)
    {
        Pending.Dec();
        Duration.Observe(seconds);
    }

    public static void TaskFailed()
    {
        Pending.Dec();
        Failed.Inc();
    }
    
    public static void TaskFaulted() => Failed.Inc();

    public static void TaskRetry()
    {
        Pending.Dec();
        Retries.Inc();
    }
}