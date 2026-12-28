using LowCodePlatform.Workflow.Application.Abstractions;

namespace LowCodePlatform.Api.Workers;

/// <summary>
/// Optional background workflow timer poller. Registered only when
/// <c>Workflow:Timers:BackgroundEnabled=true</c>; disabled by default so tests and manual
/// operations triggers remain deterministic. Polls at <c>Workflow:Timers:PollIntervalSeconds</c>
/// (default 30, minimum 1) and always relies on the server-side <see cref="TimeProvider"/>.
/// </summary>
public sealed class WorkflowTimerWorker : BackgroundService
{
    private const int DefaultPollIntervalSeconds = 30;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IConfiguration _configuration;
    private readonly ILogger<WorkflowTimerWorker> _logger;

    public WorkflowTimerWorker(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IConfiguration configuration,
        ILogger<WorkflowTimerWorker> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(ReadPollIntervalSeconds());

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var runtime = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
                await runtime.ProcessDueTimersAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Background workflow timer processing failed.");
            }

            try
            {
                await Task.Delay(interval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private int ReadPollIntervalSeconds()
    {
        var raw = _configuration["Workflow:Timers:PollIntervalSeconds"];
        return int.TryParse(raw, out var value)
            ? Math.Max(1, value)
            : DefaultPollIntervalSeconds;
    }
}

public static class WorkflowTimerWorkerRegistration
{
    /// <summary>
    /// Registers <see cref="WorkflowTimerWorker"/> only when
    /// <c>Workflow:Timers:BackgroundEnabled</c> is <c>true</c>, mirroring the Outbox background
    /// switch so tests and manual triggers remain deterministic by default.
    /// </summary>
    public static IServiceCollection AddWorkflowTimerWorkerIfEnabled(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (string.Equals(
                configuration["Workflow:Timers:BackgroundEnabled"],
                "true",
                StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<WorkflowTimerWorker>();
        }

        return services;
    }
}
