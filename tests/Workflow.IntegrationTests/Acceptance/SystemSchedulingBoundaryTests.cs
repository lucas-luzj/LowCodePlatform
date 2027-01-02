using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Api.Workers;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.IntegrationTests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Acceptance;

public sealed class SystemSchedulingBoundaryTests : WorkflowIntegrationTestBase
{
    private static WorkflowStep EndStep(string stepId) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeEnd,
        Transitions = []
    };

    private static WorkflowStep EventWaitStep(string stepId, string eventName, int timeoutSeconds, string target) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeEventWait,
        Wait = new WorkflowWaitDefinition
        {
            EventName = eventName,
            TimeoutSeconds = timeoutSeconds
        },
        Transitions = [new WorkflowTransition { To = target }]
    };

    private static WorkflowStep TimerStep(string stepId, int durationSeconds, string target) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeTimer,
        Wait = new WorkflowWaitDefinition { DurationSeconds = durationSeconds },
        Transitions = [new WorkflowTransition { To = target }]
    };

    private static WorkflowStep HumanTaskStep(string stepId, int dueSeconds, string timeoutTarget) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeHumanTask,
        Task = new WorkflowTaskDefinition
        {
            Title = "timer boundary review",
            Description = "Workflow timer boundary test task",
            CandidateRoles = [SalesManagerRole],
            CandidateDepartments = [],
            DueSeconds = dueSeconds,
            Priority = 100
        },
        Transitions =
        [
            new WorkflowTransition
            {
                To = timeoutTarget,
                When = Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"task_status"},"right":{"kind":"literal","value":"Expired"}}""")
            }
        ]
    };

    private static WorkflowDefinitionDocument BuildDoc(string workflowId, params WorkflowStep[] steps) => new()
    {
        WorkflowId = workflowId,
        Version = 1,
        Name = $"Workflow {workflowId}",
        Steps = steps
    };

    private static async Task AssertErrorAsync(HttpResponseMessage response, int expectedStatus, string expectedCode)
    {
        Assert.Equal(expectedStatus, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
    }

    private static Task<HttpResponseMessage> SendWithAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? json,
        string? apiKey)
    {
        var request = new HttpRequestMessage(method, path);
        if (apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request);
    }

    [PostgresFact]
    public async Task BC004_I01_OldRuntimeEventAndTimerRoutes_Removed()
    {
        var instanceId = Guid.NewGuid();
        var oldEventsPath = $"/api/v1/runtime/workflows/instances/{instanceId:D}/events";
        const string oldTimersPath = "/api/v1/runtime/workflows/process-due-timers";
        const string body = """{"step_id":"await_event","event_id":"evt-old"}""";

        using (var eventsResponse = await SendAsync(
                   HttpMethod.Post,
                   oldEventsPath,
                   body,
                   OperatorApiKey))
        {
            Assert.True(
                eventsResponse.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed,
                $"Expected 404/405 but got {(int)eventsResponse.StatusCode}.");
        }

        using (var timersResponse = await SendAsync(
                   HttpMethod.Post,
                   oldTimersPath,
                   """{"now":"2099-01-01T00:00:00Z"}""",
                   OperatorApiKey))
        {
            Assert.True(
                timersResponse.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed,
                $"Expected 404/405 but got {(int)timersResponse.StatusCode}.");
        }
    }

    [PostgresFact]
    public async Task BC004_I02_IntegrationGateway_AuthBoundary_Idempotency_AndConflict()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_integration_gateway",
            EventWaitStep("await_event", "payment.confirmed", 3600, "done"),
            EndStep("done")));
        var started = await StartWorkflowAsync("wf_integration_gateway");
        var instanceId = started.Instance.Id;
        var path = $"/api/v1/integration/workflows/instances/{instanceId:D}/events";
        const string body = """{"step_id":"await_event","event_id":"evt-gw-1","payload":{"paid":true}}""";

        using (var unauth = await SendAsync(HttpMethod.Post, path, body, apiKey: null))
        {
            Assert.Equal(401, (int)unauth.StatusCode);
        }

        using (var business = await SendAsync(HttpMethod.Post, path, body, OperatorApiKey))
        {
            await AssertErrorAsync(business, 403, WorkflowErrorCodes.Forbidden);
        }

        using (var admin = await SendAsync(HttpMethod.Post, path, body, DefaultApiKey))
        {
            Assert.Equal(200, (int)admin.StatusCode);
            var delivered = await ReadJsonAsync(admin);
            Assert.False(delivered.GetProperty("duplicate").GetBoolean());
            Assert.True(delivered.GetProperty("advanced").GetBoolean());
            Assert.Equal(
                WorkflowContractConstants.InstanceStatusCompleted,
                delivered.GetProperty("instance").GetProperty("instance").GetProperty("status").GetString());
        }

        using (var duplicate = await SendAsync(HttpMethod.Post, path, body, DefaultApiKey))
        {
            Assert.Equal(200, (int)duplicate.StatusCode);
            var delivered = await ReadJsonAsync(duplicate);
            Assert.True(delivered.GetProperty("duplicate").GetBoolean());
            Assert.False(delivered.GetProperty("advanced").GetBoolean());
        }

        var audits = await Database.ListHttpRequestAuditsAsync("POST " + path);
        Assert.Contains(audits, audit =>
            audit.Result == "200"
            && audit.DetailsJson.Contains("\"bootstrap\"", StringComparison.Ordinal)
            && audit.DetailsJson.Contains("true", StringComparison.Ordinal));

        var second = await StartWorkflowAsync("wf_integration_gateway");
        var wrongStepPath = $"/api/v1/integration/workflows/instances/{second.Instance.Id:D}/events";
        using (var wrongStep = await SendAsync(
                   HttpMethod.Post,
                   wrongStepPath,
                   """{"step_id":"no_such_step","event_id":"evt-gw-2"}""",
                   DefaultApiKey))
        {
            await AssertErrorAsync(wrongStep, 409, WorkflowErrorCodes.WaitTransitionInvalid);
        }

        using (var invalidBody = await SendAsync(
                   HttpMethod.Post,
                   wrongStepPath,
                   """{"step_id":"await_event"}""",
                   DefaultApiKey))
        {
            await AssertErrorAsync(invalidBody, 400, WorkflowErrorCodes.InvalidRequest);
        }
    }

    [PostgresFact]
    public async Task BC004_I03_ManagementTimerTrigger_BootstrapOnly_IgnoresClientNow()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_management_timer",
            TimerStep("wait_timer", 3600, "done"),
            EndStep("done")));

        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var factory = CreateFactory(services => services.AddSingleton<TimeProvider>(clock));
        var operatorPrincipal = await GetPrincipalAsync(OperatorId, factory);
        var started = await StartWorkflowAsync("wf_management_timer", factory: factory);
        using var client = factory.CreateClient();
        const string path = "/api/v1/management/workflows/process-due-timers";

        using (var business = await SendWithAsync(
                   client,
                   HttpMethod.Post,
                   path,
                   """{"now":"2099-01-01T00:00:00Z"}""",
                   OperatorApiKey))
        {
            await AssertErrorAsync(business, 403, WorkflowErrorCodes.Forbidden);
        }

        clock.Advance(TimeSpan.FromSeconds(10));

        // A far-future client supplied `now` must be ignored: the server clock is only 10s ahead.
        using (var farFuture = await SendWithAsync(
                   client,
                   HttpMethod.Post,
                   path,
                   """{"now":"2099-01-01T00:00:00Z"}""",
                   DefaultApiKey))
        {
            Assert.Equal(200, (int)farFuture.StatusCode);
            var body = await ReadJsonAsync(farFuture);
            Assert.Equal(0, body.GetProperty("processed").GetInt32());
        }

        var stillWaiting = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(started.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, stillWaiting.Instance.Status);
        Assert.Equal("wait_timer", stillWaiting.Instance.CurrentStepId);
        Assert.Equal(WorkflowContractConstants.WaitStatusWaiting, Assert.Single(stillWaiting.WaitStates).Status);

        clock.Advance(TimeSpan.FromSeconds(3600));

        // A past client supplied `now` must be ignored as well: the server clock is now due.
        using (var due = await SendWithAsync(
                   client,
                   HttpMethod.Post,
                   path,
                   """{"now":"2000-01-01T00:00:00Z"}""",
                   DefaultApiKey))
        {
            Assert.Equal(200, (int)due.StatusCode);
            var body = await ReadJsonAsync(due);
            Assert.True(body.GetProperty("processed").GetInt32() >= 1);
        }

        var completed = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(started.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, completed.Instance.Status);
        Assert.Equal("done", completed.Instance.CurrentStepId);
        Assert.Equal(WorkflowContractConstants.WaitStatusCompleted, Assert.Single(completed.WaitStates).Status);

        var audits = await Database.ListHttpRequestAuditsAsync("POST " + path);
        Assert.Contains(audits, audit =>
            audit.Result == "200"
            && audit.DetailsJson.Contains("\"bootstrap\"", StringComparison.Ordinal)
            && audit.DetailsJson.Contains("true", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task BC004_I04_ProcessDueTimers_UsesInjectedTimeProviderOnly()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_due_human_task",
            HumanTaskStep("review", 3600, "timeout_end"),
            EndStep("timeout_end")));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_due_timer",
            TimerStep("wait_timer", 3600, "done"),
            EndStep("done")));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_due_event_wait",
            new WorkflowStep
            {
                StepId = "await_event",
                Type = WorkflowContractConstants.StepTypeEventWait,
                Wait = new WorkflowWaitDefinition { EventName = "payment.confirmed", TimeoutSeconds = 3600 },
                Transitions =
                [
                    new WorkflowTransition
                    {
                        To = "timeout_end",
                        When = Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"wait_status"},"right":{"kind":"literal","value":"Expired"}}""")
                    }
                ]
            },
            EndStep("timeout_end")));

        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var factory = CreateFactory(services => services.AddSingleton<TimeProvider>(clock));
        var operatorPrincipal = await GetPrincipalAsync(OperatorId, factory);
        var humanTaskStarted = await StartWorkflowAsync("wf_due_human_task", factory: factory);
        var timerStarted = await StartWorkflowAsync("wf_due_timer", factory: factory);
        var eventStarted = await StartWorkflowAsync("wf_due_event_wait", factory: factory);

        clock.Advance(TimeSpan.FromSeconds(3599));
        var early = await WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync(), factory);
        Assert.Equal(0, early);

        var taskRow = await Database.GetWorkflowTaskRowAsync(Assert.Single(humanTaskStarted.HumanTasks).Id);
        Assert.Equal(WorkflowContractConstants.TaskStatusPending, taskRow!.Status);
        var timerDetail = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(timerStarted.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.WaitStatusWaiting, Assert.Single(timerDetail.WaitStates).Status);
        var eventDetail = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(eventStarted.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.WaitStatusWaiting, Assert.Single(eventDetail.WaitStates).Status);

        clock.Advance(TimeSpan.FromSeconds(2));
        var due = await WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync(), factory);
        Assert.Equal(3, due);

        var expiredTaskRow = await Database.GetWorkflowTaskRowAsync(Assert.Single(humanTaskStarted.HumanTasks).Id);
        Assert.Equal(WorkflowContractConstants.TaskStatusExpired, expiredTaskRow!.Status);
        var humanTaskDetail = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(humanTaskStarted.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, humanTaskDetail.Instance.Status);
        Assert.Equal("timeout_end", humanTaskDetail.Instance.CurrentStepId);

        var timerCompleted = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(timerStarted.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, timerCompleted.Instance.Status);
        Assert.Equal("done", timerCompleted.Instance.CurrentStepId);
        Assert.Equal(WorkflowContractConstants.WaitStatusCompleted, Assert.Single(timerCompleted.WaitStates).Status);

        var eventExpired = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(eventStarted.Instance.Id, operatorPrincipal),
            factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, eventExpired.Instance.Status);
        Assert.Equal("timeout_end", eventExpired.Instance.CurrentStepId);
        Assert.Equal(WorkflowContractConstants.WaitStatusExpired, Assert.Single(eventExpired.WaitStates).Status);
    }
}

public sealed class WorkflowTimerWorkerTests
{
    private sealed class RecordingWorkflowRuntime : IWorkflowRuntime
    {
        private readonly TaskCompletionSource _secondCall =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _firstCall =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public DateTimeOffset? LastCallAt { get; private set; }

        public Task FirstCall => _firstCall.Task;

        public Task SecondCall => _secondCall.Task;

        public Task<int> ProcessDueTimersAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCallAt = DateTimeOffset.UtcNow;
            _firstCall.TrySetResult();
            if (CallCount == 1)
            {
                throw new InvalidOperationException("Simulated timer failure.");
            }

            if (CallCount >= 2)
            {
                _secondCall.TrySetResult();
            }

            return Task.FromResult(1);
        }

        public Task<WorkflowInstanceDetail> StartAsync(WorkflowStartCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> ResumeAsync(Guid instanceId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> CancelAsync(Guid instanceId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> GetInstanceAsync(Guid instanceId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> MigrateInstanceAsync(Guid instanceId, int targetVersion, string approvedBy, string? approvalNote, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<HumanTask>> ListTasksAsync(LowCodePlatform.Authorization.Contracts.PrincipalContext principal, string? status, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HumanTask> GetTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HumanTask> ClaimTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> CompleteTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, JsonElement? input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> RejectTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, string? reason, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HumanTask> TransferTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, Guid toPrincipalId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HumanTask> ClaimTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, int expectedVersion, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> CompleteTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, int expectedVersion, JsonElement? input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowInstanceDetail> RejectTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, int expectedVersion, string? reason, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HumanTask> TransferTaskAsync(Guid taskId, LowCodePlatform.Authorization.Contracts.PrincipalContext principal, int expectedVersion, Guid toPrincipalId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkflowEventDeliveryResult> DeliverEventAsync(Guid instanceId, string stepId, string eventId, JsonElement? payload, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task BC004_I05_WorkerPollsOnInterval_AndContinuesAfterFailure()
    {
        var runtime = new RecordingWorkflowRuntime();
        var services = new ServiceCollection();
        services.AddSingleton<IWorkflowRuntime>(runtime);
        await using var provider = services.BuildServiceProvider();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workflow:Timers:PollIntervalSeconds"] = "1"
            })
            .Build();

        var worker = new WorkflowTimerWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            configuration,
            NullLogger<WorkflowTimerWorker>.Instance);

        var stopwatch = Stopwatch.StartNew();
        await worker.StartAsync(CancellationToken.None);
        var completed = await Task.WhenAny(runtime.SecondCall, Task.Delay(TimeSpan.FromSeconds(10)));
        await worker.StopAsync(CancellationToken.None);
        stopwatch.Stop();

        Assert.Same(runtime.SecondCall, completed);
        Assert.True(runtime.CallCount >= 2);
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(500),
            $"Expected the worker to wait between polls but elapsed was {stopwatch.Elapsed}.");
    }

    [Fact]
    public void BC004_AC04_BackgroundEnabled_RegistersTimerWorker_DefaultDisabled()
    {
        var enabled = new ServiceCollection();
        enabled.AddWorkflowTimerWorkerIfEnabled(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workflow:Timers:BackgroundEnabled"] = "true"
            })
            .Build());
        var descriptor = Assert.Single(
            enabled,
            candidate => candidate.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
        Assert.Equal(typeof(WorkflowTimerWorker), descriptor.ImplementationType);

        var disabled = new ServiceCollection();
        disabled.AddWorkflowTimerWorkerIfEnabled(new ConfigurationBuilder().Build());
        Assert.DoesNotContain(
            disabled,
            candidate => candidate.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
    }
}
