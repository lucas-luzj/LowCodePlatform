# 第 2 轮 · Wave 0–1 复核与 Wave 1R 建议

| 项 | 内容 |
|---|---|
| 会话 | ChatGPT 分享会话《项目代码审核报告》（10 轮，2026-12-29 ~ 2026-12-30） |
| 轮次 | 第 2 轮 / 共 10 轮 |
| 时间 | 2026-12-29 07:29（GMT+8） |
| 用户提问 | Wave 0–1 已完成 |
| 产出类型 | 复核结论（针对提交 6bdf4fc） |
| 会话链接 | https://chatgpt.com/share/6b35191e-3800-83ee-9acd-a642ada30c4b |

> 以下为助手回复正文。原文中的 ChatGPT 富文本组件（box / badge / row / grid / list / title / WritingBlock 等）已清洗为标准 Markdown，文字内容未改动；示意图占位（AsyncImage）已去除。

---

我已经看到 GitHub `main` 上的新提交 **`6bdf4fc`（Wave 0–1 已完成）**。它不只是更新任务状态，确实提交了实质性整改：

- 新增 GitHub Actions CI，包含后端、前端、Playwright E2E 和统一合并门禁。
- 新增 Workflow 事件收件箱迁移 `010`，并补充事件崩溃恢复、重复投递和并发测试。
- 新增真实 PostgreSQL + Platform.Api + Chromium 的 E2E 工程。
- 补充 Operation 幂等重放输出投影，以及相关安全测试。
- 修正前端 API 认证 Header，使其与后端 Bearer 认证契约一致。

我会以这个提交为新的审查基线，而不是直接把“Wave 0–1 已完成”视为验收通过。尤其要区分：**代码和本地测试完成，不等于 GitHub Actions 托管环境已经通过。**

### 独立复核结论：暂不建议关闭 Wave 0–1

我检查了新提交涉及的核心代码。Operation 幂等重放、事件收件箱和 E2E 工程有明显进展，但仍发现一个之前已经指出的 **P1 安全问题没有真正关闭**，另有一个 P2 权限问题仍然存在。

#### 1. P1：Workflow 已认领任务仍可能被其他候选人完成或拒绝

涉及：

- `WorkflowRuntime.cs`：`EnsureCanHandleTask()`，约第 2003 行
- `PostgresWorkflowStore.cs`：`TryCompleteHumanTaskAsync()`，约第 240 行
- `PostgresWorkflowStore.cs`：`TryRejectHumanTaskAsync()`，约第 265 行

当前代码逻辑：

```csharp
private static void EnsureCanHandleTask(
    PrincipalContext principal,
    HumanTask task)
{
    if (task.AssigneePrincipalId == principal.PrincipalId)
        return;

    if (!IsCandidateAuthorized(principal, task))
        throw new WorkflowException(...);
}
```

问题在于：任务已经处于 `Claimed` 状态时，如果 B 仍然符合候选角色条件，即使任务已经由 A 认领，B 仍能通过候选人检查。

数据库更新也没有补上这道防线：

```sql
WHERE id = @id
  AND status = 'Claimed'
```

这里没有检查 `claimed_by = @principal_id`。

拒绝操作同样存在问题：候选人可以对其他人已经认领的任务执行拒绝。

**整改要求：**

- `Pending`：符合候选条件的人可以认领；是否允许直接拒绝，应明确业务规则。
- `Claimed`：只有当前认领人可以完成、拒绝或转交。
- SQL 更新必须同时验证状态和当前认领人，不能只依赖 C# 前置检查。
- 转交操作必须验证原认领人，防止并发转交覆盖。
- 增加 A、B 两名候选人交叉操作及并发竞争测试。

这是安全边界问题，建议作为 Wave 1 的阻断项重新打开。

#### 2. P2：TaskParticipant 仍然无法按任务参与者身份读取实例

涉及 `WorkflowRuntime.cs` 的 `EnsureInstanceAccess()`，约第 1977 行。

目前允许：

- 流程发起人；
- 管理相关部门的人员；
- `workflow_admin`；
- `platform_admin`。

但没有把合法任务认领人、候选人纳入实例访问策略。

因此可能出现：

1. 用户是某个人工任务的合法处理人；
2. 用户可以看到并处理任务；
3. 用户却无法通过实例读取接口查看对应流程；
4. 完成任务后返回的实例详情又可能包含超出其实际职责范围的数据。

建议不要简单地给 TaskParticipant 开放整个实例，而是设计分层读取权限：

- 实例基本信息；
- 当前任务及处理所需上下文；
- 审批历史；
- 完整流程上下文；
- 敏感业务字段。

不同角色只获得完成工作所必需的信息。

#### 3. 已经看到的整改进展

| 审查项目 | 当前判断 |
|---|---|
| Operation 幂等重放记录权限复核 | 代码已补充 |
| 重放输出按当前字段策略投影 | 代码已补充 |
| 缺失或软删除目标记录的重放处理 | 代码已补充 |
| Workflow 外部事件持久化 | 已新增迁移 010 |
| Workflow 事件崩溃恢复 | 已新增恢复测试 |
| 事件并发处理 | 已新增并发测试 |
| 前后端认证 Header 一致性 | 已修正 |
| GitHub Actions CI | 首次运行中 |
| Playwright 真实浏览器 E2E | 已提交工程和用例 |
| Workflow 已认领任务的认领人校验 | 仍有 P1 |
| TaskParticipant 实例读取权限 | 仍待整改 |

#### 4. GitHub Actions 当前状态

我查到了提交 `6bdf4fc` 对应的 GitHub Actions 运行记录：

CI Run #1

Run ID: 52408647705

| Job | 当前状态 |
|---|---|
| backend | 运行中 |
| frontend | 运行中 |
| e2e | 运行中 |

目前还不能确认 GitHub 托管环境的最终结果。等它结束后，还需要核对 `merge-gate`、实际测试结果，以及是否配置了 Required Status Checks。

### 建议下一步

我建议不要直接进入 Phase D，而是先进行一个很小的收尾波次：

**Wave 1R：安全缺陷复开与最终验收**

1. 修复 Workflow 认领人权限漏洞。
2. 补齐 TaskParticipant 实例访问策略。
3. 增加真实 PostgreSQL 集成测试，验证跨候选人操作确实被拒绝。
4. 等待 GitHub Actions 全部完成，检查真实 CI 结果。
5. 更新验收报告，只把有代码、测试和实际运行证据的问题标记为关闭。

完成这几个项目后，再正式冻结 B/C 阶段，进入 Phase D 的业务模块设计器开发。

**我的建议是：先不要让 Agent 开始 Phase D。** 先把这两个权限问题处理干净，避免后续业务模块建立在不可靠的安全基础上。

我可以继续以 `6bdf4fc` 为基线，生成一份精确到文件、方法、测试场景和验收条件的《Wave 1R 安全复核整改任务书》。
