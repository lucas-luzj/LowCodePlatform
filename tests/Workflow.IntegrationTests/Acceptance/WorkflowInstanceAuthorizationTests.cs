using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Acceptance;

public sealed class WorkflowInstanceAuthorizationTests : WorkflowIntegrationTestBase
{
    private const string BootstrapForbiddenCode = "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN";

    private static WorkflowDefinitionDocument BuildApprovalWorkflow(string workflowId) => new()
    {
        WorkflowId = workflowId,
        Version = 1,
        Name = $"Workflow {workflowId}",
        Steps =
        [
            new WorkflowStep
            {
                StepId = "review",
                Type = WorkflowContractConstants.StepTypeHumanTask,
                Task = new WorkflowTaskDefinition
                {
                    Title = "instance authorization review",
                    Description = "Workflow instance authorization test task",
                    CandidateRoles = [SalesManagerRole],
                    CandidateDepartments = [],
                    DueSeconds = 3600,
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
    };

    private static WorkflowDefinitionDocument BuildResumeOperationWorkflow(string workflowId, string operationId) => new()
    {
        WorkflowId = workflowId,
        Version = 1,
        Name = $"Workflow {workflowId}",
        Steps =
        [
            new WorkflowStep
            {
                StepId = "review",
                Type = WorkflowContractConstants.StepTypeHumanTask,
                Task = new WorkflowTaskDefinition
                {
                    Title = "resume review",
                    Description = "Workflow resume principal test task",
                    CandidateRoles = [SalesManagerRole],
                    CandidateDepartments = [],
                    DueSeconds = 3600,
                    Priority = 100
                },
                Transitions = [new WorkflowTransition { To = "run_op" }]
            },
            new WorkflowStep
            {
                StepId = "run_op",
                Type = WorkflowContractConstants.StepTypeOperation,
                OperationId = operationId,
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
    };

    private async Task<PrincipalContext> CreateDepartmentManagerAsync(string username)
    {
        var principalId = await Database.CreatePrincipalAsync(
            username,
            null,
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Workflow Dept Manager");
        await Database.AssignRoleAsync(principalId, SalesOperatorRole);
        await Database.UpsertMembershipAsync(principalId, DepartmentId, isPrimary: true, isManager: true);
        return await GetPrincipalAsync(principalId);
    }

    private async Task<PrincipalContext> CreateAdminPrincipalAsync(string username, string roleCode)
    {
        await Database.CreateRoleAsync(roleCode);
        var principalId = await Database.CreatePrincipalAsync(
            username,
            null,
            isActive: true,
            departmentId: DepartmentId,
            displayName: username);
        await Database.AssignRoleAsync(principalId, roleCode);
        await Database.UpsertMembershipAsync(principalId, DepartmentId, isPrimary: true);
        await GrantApplicationAccessAsync(roleCode);
        return await GetPrincipalAsync(principalId);
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, int expectedStatus, string expectedCode)
    {
        Assert.Equal(expectedStatus, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task WorkflowActionPort_ResolvesPinnedPublishedVersionAndAuthorizedTaskTarget()
    {
        const string workflowId = "wf_operation_action_port";
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = workflowId,
            Version = 1,
            Name = workflowId,
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "review",
                    Type = WorkflowContractConstants.StepTypeHumanTask,
                    Task = new WorkflowTaskDefinition
                    {
                        Title = "Operation action port review",
                        CandidateRoles = [SalesOperatorRole],
                        CandidateDepartments = [],
                        DueSeconds = 3600,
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
        var started = await StartWorkflowAsync(workflowId);
        var task = Assert.Single(started.HumanTasks);
        var principal = await GetPrincipalAsync(OperatorId);
        var outsider = await GetPrincipalAsync(OutsiderId);

        await using var scope = Factory.Services.CreateAsyncScope();
        var port = scope.ServiceProvider.GetRequiredService<IWorkflowActionPort>();

        Assert.Equal(
            1,
            await port.ResolvePublishedWorkflowVersionAsync(ApplicationId, SalesDemoApplication, workflowId, null));
        Assert.Null(await port.ResolvePublishedWorkflowVersionAsync(ApplicationId, SalesDemoApplication, workflowId, 2));
        Assert.Null(await port.ResolvePublishedWorkflowVersionAsync(Guid.NewGuid(), SalesDemoApplication, workflowId, 1));
        Assert.Null(await port.ResolvePublishedWorkflowVersionAsync(ApplicationId, "another_application", workflowId, 1));

        var target = await port.ResolveTaskTargetAsync(
            started.Instance.ApplicationDbId,
            task.Id,
            principal);
        Assert.NotNull(target);
        Assert.Equal(started.Instance.Id, target!.WorkflowInstanceId);
        Assert.Equal(task.Id, target.TaskId);
        Assert.Equal("sales_order", target.TargetEntityId);
        Assert.Equal(OrderId, target.TargetRecordId);
        Assert.Equal(1, target.WorkflowVersion);

        Assert.Null(await port.ResolveTaskTargetAsync(
            started.Instance.ApplicationDbId,
            task.Id,
            outsider));
        Assert.Null(await port.ResolveTaskTargetAsync(
            Guid.NewGuid(),
            task.Id,
            principal));
    }

    [PostgresFact]
    public async Task Workflow_I06_Initiator_GetResumeCancel_Succeeds()
    {
        await RegisterWorkflowAsync(BuildApprovalWorkflow("wf_auth_owner"));
        var started = await StartWorkflowAsync("wf_auth_owner");
        var operatorPrincipal = await GetPrincipalAsync(OperatorId);

        await WithRuntimeAsync(async runtime =>
        {
            var loaded = await runtime.GetInstanceAsync(started.Instance.Id, operatorPrincipal);
            Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, loaded.Instance.Status);
            Assert.Equal("review", loaded.Instance.CurrentStepId);

            var resumed = await runtime.ResumeAsync(started.Instance.Id, operatorPrincipal);
            Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, resumed.Instance.Status);
            Assert.Equal("review", resumed.Instance.CurrentStepId);

            var cancelled = await runtime.CancelAsync(started.Instance.Id, operatorPrincipal);
            Assert.Equal(WorkflowContractConstants.InstanceStatusCancelled, cancelled.Instance.Status);
            Assert.Equal(
                WorkflowContractConstants.TaskStatusCancelled,
                Assert.Single(cancelled.HumanTasks).Status);
        });
    }

    [PostgresFact]
    public async Task Workflow_I07_UnrelatedUser_GetResumeCancel_ForbiddenAndUnchanged()
    {
        await RegisterWorkflowAsync(BuildApprovalWorkflow("wf_auth_outsider"));
        var started = await StartWorkflowAsync("wf_auth_outsider");
        var outsider = await GetPrincipalAsync(OutsiderId);
        var taskId = Assert.Single(started.HumanTasks).Id;

        var beforeInstance = await Database.GetWorkflowInstanceRowAsync(started.Instance.Id);
        var beforeTask = await Database.GetWorkflowTaskRowAsync(taskId);
        Assert.NotNull(beforeInstance);
        Assert.NotNull(beforeTask);

        await WithRuntimeAsync(async runtime =>
        {
            var getError = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.GetInstanceAsync(started.Instance.Id, outsider));
            Assert.Equal(WorkflowErrorCodes.Forbidden, getError.Code);
            Assert.Equal(403, getError.HttpStatusCode);

            var resumeError = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.ResumeAsync(started.Instance.Id, outsider));
            Assert.Equal(WorkflowErrorCodes.Forbidden, resumeError.Code);
            Assert.Equal(403, resumeError.HttpStatusCode);

            var cancelError = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CancelAsync(started.Instance.Id, outsider));
            Assert.Equal(WorkflowErrorCodes.Forbidden, cancelError.Code);
            Assert.Equal(403, cancelError.HttpStatusCode);
        });

        var afterInstance = await Database.GetWorkflowInstanceRowAsync(started.Instance.Id);
        var afterTask = await Database.GetWorkflowTaskRowAsync(taskId);
        Assert.NotNull(afterInstance);
        Assert.NotNull(afterTask);
        Assert.Equal(beforeInstance!.Status, afterInstance!.Status);
        Assert.Equal(beforeInstance.CurrentStepId, afterInstance.CurrentStepId);
        Assert.Equal(beforeInstance.CompletedAt, afterInstance.CompletedAt);
        Assert.Equal(beforeTask!.Status, afterTask!.Status);
    }

    [PostgresFact]
    public async Task Workflow_I08_DepartmentManagerAndAdminRoles_CanGetAndResume()
    {
        await RegisterWorkflowAsync(BuildApprovalWorkflow("wf_auth_allowed"));
        var started = await StartWorkflowAsync("wf_auth_allowed");

        var departmentManager = await CreateDepartmentManagerAsync("wf.dept.manager");
        var workflowAdmin = await CreateAdminPrincipalAsync("wf.admin", "workflow_admin");
        var platformAdmin = await CreateAdminPrincipalAsync("wf.platform.admin", "platform_admin");

        foreach (var principal in new[] { departmentManager, workflowAdmin, platformAdmin })
        {
            await WithRuntimeAsync(async runtime =>
            {
                var loaded = await runtime.GetInstanceAsync(started.Instance.Id, principal);
                Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, loaded.Instance.Status);
                Assert.Equal("review", loaded.Instance.CurrentStepId);

                var resumed = await runtime.ResumeAsync(started.Instance.Id, principal);
                Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, resumed.Instance.Status);
                Assert.Equal("review", resumed.Instance.CurrentStepId);
                return true;
            });
        }
    }

    [PostgresFact]
    public async Task Workflow_TaskParticipants_CanReadInstanceButCannotResumeOrCancel()
    {
        var definition = BuildApprovalWorkflow("wf_auth_task_participant");
        var review = definition.Steps[0] with
        {
            Task = definition.Steps[0].Task! with
            {
                CandidateDepartments = [DepartmentId.ToString("D")]
            }
        };
        await RegisterWorkflowAsync(definition with { Steps = [review, definition.Steps[1]] });
        var started = await StartWorkflowAsync("wf_auth_task_participant");
        var manager = await GetPrincipalAsync(ManagerId);
        var manager2 = await GetPrincipalAsync(Manager2Id);
        var outsider = await GetPrincipalAsync(OutsiderId);
        var otherDepartmentId = await Database.CreateDepartmentAsync(
            "wf_other_department",
            "Workflow Other Department");
        var crossDepartmentId = await Database.CreatePrincipalAsync(
            "wf.cross.department",
            null,
            isActive: true,
            departmentId: otherDepartmentId,
            displayName: "Cross Department Manager");
        await Database.AssignRoleAsync(crossDepartmentId, SalesManagerRole);
        await Database.UpsertMembershipAsync(
            crossDepartmentId,
            otherDepartmentId,
            isPrimary: true);
        var crossDepartment = await GetPrincipalAsync(crossDepartmentId);

        await WithRuntimeAsync(async runtime =>
        {
            var loaded = await runtime.GetInstanceAsync(started.Instance.Id, manager);
            Assert.Equal(started.Instance.Id, loaded.Instance.Id);

            var resume = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.ResumeAsync(started.Instance.Id, manager));
            Assert.Equal(WorkflowErrorCodes.Forbidden, resume.Code);
            var cancel = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CancelAsync(started.Instance.Id, manager));
            Assert.Equal(WorkflowErrorCodes.Forbidden, cancel.Code);

            await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.GetInstanceAsync(started.Instance.Id, outsider));
            await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.GetInstanceAsync(started.Instance.Id, crossDepartment));

            var taskId = Assert.Single(started.HumanTasks).Id;
            await runtime.ClaimTaskAsync(taskId, manager);
            await runtime.TransferTaskAsync(taskId, manager, Manager2Id);

            var originalCandidateRead = await runtime.GetInstanceAsync(started.Instance.Id, manager);
            var currentAssigneeRead = await runtime.GetInstanceAsync(started.Instance.Id, manager2);
            Assert.Equal(taskId, Assert.Single(originalCandidateRead.HumanTasks).Id);
            Assert.Equal(taskId, Assert.Single(currentAssigneeRead.HumanTasks).Id);
        });
    }

    [PostgresFact]
    public async Task Workflow_I09_Http_Unauthenticated401_Bootstrap403_BusinessPrincipalAuthorized()
    {
        await RegisterWorkflowAsync(BuildApprovalWorkflow("wf_auth_http"));
        var started = await StartWorkflowAsync("wf_auth_http");
        var instanceId = started.Instance.Id;
        var getPath = $"/api/v1/runtime/workflows/instances/{instanceId:D}";
        var resumePath = $"/api/v1/runtime/workflows/instances/{instanceId:D}/resume";
        var cancelPath = $"/api/v1/runtime/workflows/instances/{instanceId:D}/cancel";

        using (var unauthGet = await SendAsync(HttpMethod.Get, getPath, apiKey: null))
        {
            Assert.Equal(401, (int)unauthGet.StatusCode);
        }

        using (var unauthResume = await SendAsync(HttpMethod.Post, resumePath, apiKey: null))
        {
            Assert.Equal(401, (int)unauthResume.StatusCode);
        }

        using (var unauthCancel = await SendAsync(HttpMethod.Post, cancelPath, apiKey: null))
        {
            Assert.Equal(401, (int)unauthCancel.StatusCode);
        }

        using (var adminGet = await SendAsync(HttpMethod.Get, getPath, apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(adminGet, 403, BootstrapForbiddenCode);
        }

        using (var adminResume = await SendAsync(HttpMethod.Post, resumePath, apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(adminResume, 403, BootstrapForbiddenCode);
        }

        using (var adminCancel = await SendAsync(HttpMethod.Post, cancelPath, apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(adminCancel, 403, BootstrapForbiddenCode);
        }

        using (var outsiderGet = await SendAsync(HttpMethod.Get, getPath, apiKey: OutsiderApiKey))
        {
            await AssertErrorAsync(outsiderGet, 403, WorkflowErrorCodes.Forbidden);
        }

        using (var outsiderResume = await SendAsync(HttpMethod.Post, resumePath, apiKey: OutsiderApiKey))
        {
            await AssertErrorAsync(outsiderResume, 403, WorkflowErrorCodes.Forbidden);
        }

        using (var outsiderCancel = await SendAsync(HttpMethod.Post, cancelPath, apiKey: OutsiderApiKey))
        {
            await AssertErrorAsync(outsiderCancel, 403, WorkflowErrorCodes.Forbidden);
        }

        using (var getWorkflow = await SendAsync(HttpMethod.Get, getPath, apiKey: OperatorApiKey))
        {
            Assert.Equal(200, (int)getWorkflow.StatusCode);
        }

        using (var resumeWorkflow = await SendAsync(HttpMethod.Post, resumePath, apiKey: OperatorApiKey))
        {
            Assert.Equal(200, (int)resumeWorkflow.StatusCode);
        }

        using (var cancelWorkflow = await SendAsync(HttpMethod.Post, cancelPath, apiKey: OperatorApiKey))
        {
            Assert.Equal(200, (int)cancelWorkflow.StatusCode);
        }

        var row = await Database.GetWorkflowInstanceRowAsync(instanceId);
        Assert.NotNull(row);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCancelled, row!.Status);
    }

    [PostgresFact]
    public async Task Workflow_Resume_OperationStepExecutesAsCaller()
    {
        const string operationId = "wf_resume_as_caller_op";
        await RegisterAndPublishOperationAsync(operationId, CreateOperationDefinition(operationId));
        await RegisterWorkflowAsync(BuildResumeOperationWorkflow("wf_resume_as_caller", operationId));

        var started = await StartWorkflowAsync("wf_resume_as_caller", input: Json("""{"confirm":true}"""));
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, started.Instance.Status);
        var taskId = Assert.Single(started.HumanTasks).Id;

        // Simulate a crash between persisting the terminal task state and advancing the instance.
        await Database.ExecuteSqlAsync(
            $$"""
            UPDATE workflow.human_task
            SET status = 'Completed',
                completed_at = now(),
                result = '{"decision":"approved"}'::jsonb
            WHERE id = '{{taskId:D}}'
            """);

        var departmentManager = await CreateDepartmentManagerAsync("wf.resume.manager");
        await WithRuntimeAsync(async runtime =>
        {
            var resumed = await runtime.ResumeAsync(started.Instance.Id, departmentManager);
            Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, resumed.Instance.Status);
            Assert.Equal("done", resumed.Instance.CurrentStepId);
            return true;
        });

        var executions = await Database.ListOperationExecutionsAsync();
        var execution = Assert.Single(executions);
        Assert.Equal(operationId, execution.OperationId);
        Assert.Equal("Succeeded", execution.Status);
        Assert.Equal(departmentManager.PrincipalId, execution.PrincipalId);
    }
}
