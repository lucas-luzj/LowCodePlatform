using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.IntegrationTests.Support;
using LowCodePlatform.Workflow.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Acceptance;

public sealed class WorkflowEventInboxRecoveryTests : WorkflowIntegrationTestBase
{
    [PostgresFact]
    public async Task ExecuteWithInstanceLock_RollsBackEveryStoreMutationWhenCallbackFails()
    {
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = "wf_store_atomicity",
            Version = 1,
            Name = "wf_store_atomicity",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "done",
                    Type = WorkflowContractConstants.StepTypeEnd,
                    Transitions = []
                }
            ]
        });
        var started = await StartWorkflowAsync("wf_store_atomicity");
        var store = new PostgresWorkflowStore(Database.ConnectionString);
        var original = await store.GetInstanceAsync(started.Instance.Id)
            ?? throw new InvalidOperationException("The workflow instance was not persisted.");
        var changed = original with
        {
            CurrentStepId = "transaction_probe",
            Status = WorkflowContractConstants.InstanceStatusCompleted,
            UpdatedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ExecuteWithInstanceLockAsync<bool>(
                started.Instance.Id,
                async token =>
                {
                    await store.UpdateInstanceAsync(changed, token);
                    throw new InvalidOperationException("Injected failure after the first persisted mutation.");
                }));

        var after = await store.GetInstanceAsync(started.Instance.Id);
        Assert.NotNull(after);
        Assert.NotNull(after);
        Assert.Equal(original.CurrentStepId, after!.CurrentStepId);
        Assert.Equal(original.Status, after.Status);
        Assert.Equal(original.UpdatedAt, after.UpdatedAt);
    }

    [PostgresFact]
    public async Task OperationTaskActionReceipt_IsAtomicAndCompletedReceiptSurvivesRedelivery()
    {
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = "wf_operation_action_receipt",
            Version = 1,
            Name = "wf_operation_action_receipt",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "review",
                    Type = WorkflowContractConstants.StepTypeHumanTask,
                    Task = new WorkflowTaskDefinition
                    {
                        Title = "Review",
                        Description = "Operation action receipt test",
                        CandidateRoles = [SalesOperatorRole],
                        CandidateDepartments = [],
                        Priority = 100
                    },
                    Transitions = [new WorkflowTransition { To = "done" }]
                },
                new WorkflowStep
                {
                    StepId = "done",
                    Type = WorkflowContractConstants.StepTypeEnd,
                    Transitions = []
                }
            ]
        });
        var started = await StartWorkflowAsync("wf_operation_action_receipt");
        var task = Assert.Single(started.HumanTasks);
        var store = new PostgresWorkflowStore(Database.ConnectionString);
        var executionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var pending = new WorkflowOperationActionReceipt(
            executionId,
            started.Instance.ApplicationDbId,
            task.Id,
            "claim",
            new string('a', 64),
            "Pending",
            null,
            null,
            now,
            now,
            null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.TryCreateOperationActionReceiptAsync(pending));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ExecuteWithInstanceLockAsync<bool>(
                started.Instance.Id,
                async token =>
                {
                    Assert.True(await store.TryCreateOperationActionReceiptAsync(pending, token));
                    throw new InvalidOperationException("Injected crash before action completion.");
                }));
        Assert.Null(await store.GetOperationActionReceiptAsync(executionId));

        await store.ExecuteWithInstanceLockAsync(
            started.Instance.Id,
            async token =>
            {
                Assert.True(await store.TryCreateOperationActionReceiptAsync(pending, token));
                await store.CompleteOperationActionReceiptAsync(executionId, Json("""{"applied":true}"""), DateTimeOffset.UtcNow, token);
                return true;
            });

        var completed = await store.GetOperationActionReceiptAsync(executionId);
        Assert.NotNull(completed);
        Assert.Equal("Completed", completed!.Status);
        Assert.Equal(task.Id, completed.TaskId);
        Assert.Equal("claim", completed.Action);
        Assert.Equal(new string('a', 64), completed.RequestFingerprint);
        Assert.True(completed.Result!.Value.GetProperty("applied").GetBoolean());

        await store.ExecuteWithInstanceLockAsync(
            started.Instance.Id,
            async token =>
            {
                Assert.False(await store.TryCreateOperationActionReceiptAsync(pending, token));
                var replay = await store.GetOperationActionReceiptAsync(executionId, token);
                Assert.NotNull(replay);
                Assert.Equal("Completed", replay!.Status);
                return true;
            });
    }

    [PostgresFact]
    public async Task CrashAfterReceipt_ReusesOriginalDurablePayload()
    {
        var started = await StartEventWorkflowAsync("wf_inbox_after_receipt");
        var fault = new ThrowOnceFaultInjector(WorkflowEventFaultPoint.AfterReceipt);
        var faultFactory = CreateFactory(services =>
            services.AddSingleton<IWorkflowEventFaultInjector>(fault));

        await Assert.ThrowsAsync<InvalidOperationException>(() => WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-receipt",
                Json("""{"paid":true,"receipt":"original"}""")),
            faultFactory));

        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusReceived,
            await GetInboxStatusAsync(started.Instance.Id));

        var recovered = await WithRuntimeAsync(runtime => runtime.DeliverEventAsync(
            started.Instance.Id,
            "payment_event",
            "evt-receipt",
            Json("""{"paid":false,"receipt":"replacement"}""")));

        Assert.False(recovered.Duplicate);
        Assert.True(recovered.Advanced);
        Assert.Equal(WorkflowContractConstants.EventInboxStatusCompleted, recovered.Status);
        Assert.True(recovered.Instance.Instance.Context!.Value.GetProperty("paid").GetBoolean());
        Assert.Equal("original", recovered.Instance.Instance.Context!.Value.GetProperty("receipt").GetString());
    }

    [PostgresFact]
    public async Task CrashAfterWaitUpdate_ResumeReconstructsEventAndAdvancesOnce()
    {
        var started = await StartEventWorkflowAsync("wf_inbox_after_wait");
        var fault = new ThrowOnceFaultInjector(WorkflowEventFaultPoint.AfterWaitUpdate);
        var faultFactory = CreateFactory(services =>
            services.AddSingleton<IWorkflowEventFaultInjector>(fault));

        await Assert.ThrowsAsync<InvalidOperationException>(() => WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-wait",
                Json("""{"paid":true,"token":"persisted"}""")),
            faultFactory));

        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusWaitUpdated,
            await GetInboxStatusAsync(started.Instance.Id));
        Assert.Equal(
            WorkflowContractConstants.WaitStatusCompleted,
            (await GetInboxAndWaitStateAsync(started.Instance.Id)).WaitStatus);
        await ExpireInboxLeaseAsync(started.Instance.Id);

        var principal = await GetPrincipalAsync(OperatorId);
        var resumed = await WithRuntimeAsync(
            runtime => runtime.ResumeAsync(started.Instance.Id, principal));

        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, resumed.Instance.Status);
        Assert.Equal("persisted", resumed.Instance.Context!.Value.GetProperty("token").GetString());
        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusCompleted,
            await GetInboxStatusAsync(started.Instance.Id));
    }

    [PostgresFact]
    public async Task CrashDuringAdvancement_ResumeSafelyCompletesInbox()
    {
        var started = await StartEventWorkflowAsync("wf_inbox_during_advance");
        var fault = new ThrowOnceFaultInjector(WorkflowEventFaultPoint.AfterAdvancement);
        var faultFactory = CreateFactory(services =>
            services.AddSingleton<IWorkflowEventFaultInjector>(fault));

        await Assert.ThrowsAsync<InvalidOperationException>(() => WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-advance",
                Json("""{"paid":true}""")),
            faultFactory));

        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusAdvancing,
            await GetInboxStatusAsync(started.Instance.Id));
        await ExpireInboxLeaseAsync(started.Instance.Id);

        var principal = await GetPrincipalAsync(OperatorId);
        var recovered = await WithRuntimeAsync(runtime => runtime.ResumeAsync(started.Instance.Id, principal));

        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, recovered.Instance.Status);
        Assert.True(recovered.Instance.Context!.Value.GetProperty("paid").GetBoolean());
        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusCompleted,
            await GetInboxStatusAsync(started.Instance.Id));
    }

    [PostgresFact]
    public async Task CrashDuringAdvancement_WorkerRecoversWithoutRedelivery()
    {
        var started = await StartEventWorkflowAsync("wf_inbox_worker_recovery");
        var fault = new ThrowOnceFaultInjector(WorkflowEventFaultPoint.AfterAdvancement);
        var faultFactory = CreateFactory(services =>
            services.AddSingleton<IWorkflowEventFaultInjector>(fault));

        await Assert.ThrowsAsync<InvalidOperationException>(() => WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-worker-recovery",
                Json("""{"paid":true,"recovered":"worker"}""")),
            faultFactory));
        await ExpireInboxLeaseAsync(started.Instance.Id);

        var processed = await WithRuntimeAsync(
            runtime => runtime.ProcessDueTimersAsync());

        Assert.Equal(1, processed);
        var principal = await GetPrincipalAsync(OperatorId);
        var recovered = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(started.Instance.Id, principal));
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, recovered.Instance.Status);
        Assert.Equal("worker", recovered.Instance.Context!.Value.GetProperty("recovered").GetString());
        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusCompleted,
            await GetInboxStatusAsync(started.Instance.Id));
        Assert.Equal(1, await Database.CountProcessedEventsAsync(started.Instance.Id));
    }

    [PostgresFact]
    public async Task CrashDuringAdvancement_ResumeUsesWorkflowOwnerForOperationStep()
    {
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = "wf_inbox_owner_recovery",
            Version = 1,
            Name = "wf_inbox_owner_recovery",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "payment_event",
                    Type = WorkflowContractConstants.StepTypeEventWait,
                    Wait = new WorkflowWaitDefinition
                    {
                        EventName = "payment.confirmed",
                        TimeoutSeconds = 3600
                    },
                    Transitions = [new WorkflowTransition { To = "operation" }]
                },
                new WorkflowStep
                {
                    StepId = "operation",
                    Type = WorkflowContractConstants.StepTypeOperation,
                    OperationId = "capture",
                    OperationVersion = 1,
                    Transitions = [new WorkflowTransition { To = "done" }]
                },
                new WorkflowStep
                {
                    StepId = "done",
                    Type = WorkflowContractConstants.StepTypeEnd,
                    Transitions = []
                }
            ]
        });
        var started = await StartWorkflowAsync("wf_inbox_owner_recovery");
        var fault = new ThrowOnceFaultInjector(WorkflowEventFaultPoint.DuringAdvancement);
        var capturing = new CapturingOperationRuntime();
        var factory = CreateFactory(services =>
        {
            services.AddSingleton<IWorkflowEventFaultInjector>(fault);
            services.RemoveAll<IOperationRuntime>();
            services.AddSingleton<IOperationRuntime>(capturing);
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-owner",
                Json("""{"paid":true}""")),
            factory));
        await ExpireInboxLeaseAsync(started.Instance.Id);

        await Database.CreateRoleAsync("workflow_admin", "Workflow Admin");
        await Database.AssignRoleAsync(ManagerId, "workflow_admin");
        var admin = await GetPrincipalAsync(ManagerId);
        var recovered = await WithRuntimeAsync(
            runtime => runtime.ResumeAsync(started.Instance.Id, admin),
            factory);

        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, recovered.Instance.Status);
        Assert.Equal(OperatorId, Assert.Single(capturing.PrincipalIds));
        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusCompleted,
            await GetInboxStatusAsync(started.Instance.Id));
    }

    [PostgresFact]
    public async Task ConcurrentWorkers_OnlyOneAdvances_CompletedOnlyIsDuplicate()
    {
        var started = await StartEventWorkflowAsync("wf_inbox_concurrent");
        var blocker = new BlockingFaultInjector(WorkflowEventFaultPoint.DuringAdvancement);
        var blockingFactory = CreateFactory(services =>
            services.AddSingleton<IWorkflowEventFaultInjector>(blocker));

        var first = WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-concurrent",
                Json("""{"paid":true}""")),
            blockingFactory);
        await blocker.Entered.WaitAsync(TimeSpan.FromSeconds(10));

        var second = await WithRuntimeAsync(runtime => runtime.DeliverEventAsync(
            started.Instance.Id,
            "payment_event",
            "evt-concurrent",
            Json("""{"paid":false}""")));

        Assert.False(second.Duplicate);
        Assert.False(second.Advanced);
        Assert.Equal(WorkflowContractConstants.EventInboxStatusAdvancing, second.Status);

        blocker.Release();
        var completed = await first;
        Assert.True(completed.Advanced);

        var duplicate = await WithRuntimeAsync(runtime => runtime.DeliverEventAsync(
            started.Instance.Id,
            "payment_event",
            "evt-concurrent",
            Json("""{"paid":false}""")));
        Assert.True(duplicate.Duplicate);
        Assert.False(duplicate.Advanced);
        Assert.Equal(1, await Database.CountProcessedEventsAsync(started.Instance.Id));
    }

    [PostgresFact]
    public async Task LosingEventAfterWaitExpiry_IsTerminallyIgnoredNotRetriedForever()
    {
        var started = await StartEventWorkflowAsync("wf_inbox_superseded");
        var wait = Assert.Single(started.WaitStates);
        await Database.ExecuteSqlAsync(
            $$"""
            UPDATE workflow.wait_state
            SET status = 'Expired', completed_at = now()
            WHERE id = '{{wait.Id:D}}'
            """);

        var result = await WithRuntimeAsync(runtime => runtime.DeliverEventAsync(
            started.Instance.Id,
            "payment_event",
            "evt-too-late",
            Json("""{"paid":true}""")));

        Assert.True(result.Duplicate);
        Assert.False(result.Advanced);
        Assert.Equal(WorkflowContractConstants.EventInboxStatusCompleted, result.Status);
        Assert.Equal(
            WorkflowContractConstants.EventInboxStatusCompleted,
            await GetInboxStatusAsync(started.Instance.Id));
    }

    [PostgresFact]
    public async Task ForwardMigration_IsIdempotent()
    {
        var migrations = Path.Combine(FindRepositoryRoot(), "database", "migrations");
        var inboxSql = await File.ReadAllTextAsync(
            Path.Combine(migrations, "010_bc_fix_workflow_event_inbox.sql"));
        var operationActionSql = await File.ReadAllTextAsync(
            Path.Combine(migrations, "013_workflow_operation_action_idempotency.sql"));

        await Database.ExecuteSqlAsync(inboxSql);
        await Database.ExecuteSqlAsync(inboxSql);
        await Database.ExecuteSqlAsync(operationActionSql);
        await Database.ExecuteSqlAsync(operationActionSql);
    }

    private async Task<WorkflowInstanceDetail> StartEventWorkflowAsync(string workflowId)
    {
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = workflowId,
            Version = 1,
            Name = workflowId,
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "payment_event",
                    Type = WorkflowContractConstants.StepTypeEventWait,
                    Wait = new WorkflowWaitDefinition
                    {
                        EventName = "payment.confirmed",
                        TimeoutSeconds = 3600
                    },
                    Transitions = [new WorkflowTransition { To = "done" }]
                },
                new WorkflowStep
                {
                    StepId = "done",
                    Type = WorkflowContractConstants.StepTypeEnd,
                    Transitions = []
                }
            ]
        });
        return await StartWorkflowAsync(workflowId);
    }

    private async Task<string> GetInboxStatusAsync(Guid instanceId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT status FROM workflow.event_inbox WHERE instance_id = @id",
            connection);
        command.Parameters.AddWithValue("id", instanceId);
        return (string)(await command.ExecuteScalarAsync()
            ?? throw new InvalidOperationException("Inbox event was not found."));
    }

    private async Task<(string WaitStatus, Guid? CompletedBy)> GetInboxAndWaitStateAsync(Guid instanceId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT status, completed_by_event_id FROM workflow.wait_state WHERE instance_id = @id",
            connection);
        command.Parameters.AddWithValue("id", instanceId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1));
    }

    private async Task ExpireInboxLeaseAsync(Guid instanceId) =>
        await Database.ExecuteSqlAsync(
            $"UPDATE workflow.event_inbox SET lease_until = now() - INTERVAL '1 second' WHERE instance_id = '{instanceId:D}'");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "database", "migrations")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private sealed class ThrowOnceFaultInjector(WorkflowEventFaultPoint point) : IWorkflowEventFaultInjector
    {
        private int _thrown;

        public Task OnPhaseAsync(
            WorkflowEventFaultPoint phase,
            WorkflowInboxEventRecord eventRecord,
            CancellationToken cancellationToken = default)
        {
            if (phase == point && Interlocked.Exchange(ref _thrown, 1) == 0)
            {
                throw new InvalidOperationException($"Injected crash at {phase}.");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class BlockingFaultInjector(WorkflowEventFaultPoint point) : IWorkflowEventFaultInjector
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public async Task OnPhaseAsync(
            WorkflowEventFaultPoint phase,
            WorkflowInboxEventRecord eventRecord,
            CancellationToken cancellationToken = default)
        {
            if (phase != point)
            {
                return;
            }

            _entered.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class CapturingOperationRuntime : IOperationRuntime
    {
        public List<Guid> PrincipalIds { get; } = [];

        public Task<OperationExecutionResult> ExecuteAsync(
            OperationExecuteCommand command,
            CancellationToken cancellationToken = default)
        {
            PrincipalIds.Add(command.Principal.PrincipalId);
            return Task.FromResult(new OperationExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                Status = OperationContractConstants.ExecutionStatusSucceeded,
                OperationId = command.OperationRequest.OperationId,
                OperationVersion = command.OperationRequest.OperationVersion ?? 1,
                Output = Json("""{"captured":true}"""),
                IdempotencyReplayed = false,
                CorrelationId = command.CorrelationId ?? Guid.NewGuid().ToString("N"),
                Events = [],
                CompletedAt = DateTimeOffset.UtcNow
            });
        }
    }
}
