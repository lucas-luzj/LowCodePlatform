# CI 门禁说明（BC-FIX-007）

- **工作流**：`.github/workflows/ci.yml`（GitHub Actions）
- **触发**：`push`（`master`、`main`）、`pull_request`（`master`、`main`）、`workflow_dispatch`
- **权限与并发**：顶层 `permissions: contents: read`（最小权限）；`concurrency` 按 `workflow + ref` 分组并取消同 ref 进行中的旧任务；每个 job 均设置 `timeout-minutes`
- **密钥**：工作流不引用任何真实密钥、令牌或部署凭据；`postgres` service 的 `POSTGRES_PASSWORD=postgres` 仅为一次性测试容器密码，仅存在于本次 job 的临时容器中。

---

## 1. 门禁清单

| Job | 运行环境 | 门禁内容 | 失败影响 |
|---|---|---|---|
| `backend` | `ubuntu-latest` + `postgres:18` service（`5432:5432`，`pg_isready` 健康检查） | `dotnet build LowCodePlatform.sln --no-incremental -v q`（`TreatWarningsAsErrors=true`）；按测试工程**串行**执行 `tests/*/*.csproj` 全量测试（`--no-build --logger trx`），覆盖单元/契约/集成测试、PG 18 真实集成测试、安全回归与架构边界测试；上传 `TestResults/` 工件（`if: always()`） | 任一测试工程失败则 job 失败 |
| `frontend` | `ubuntu-latest` + Node.js 22（npm 缓存指向 `src/frontend/package-lock.json`） | `npm ci --prefix src/frontend`；依次 `typecheck`、`lint`、`test`、`build` | 任一命令失败则 job 失败 |
| `merge-gate` | `ubuntu-latest` | `needs: [backend, frontend]`、`if: always()`；仅当 `backend` 与 `frontend` 结果均为 `success` 时通过 | 任一上游 job 失败/取消/跳过则失败，阻止合并 |

### 1.1 环境变量

`backend` job：

- `PG_TEST_CONNECTION_STRING=Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres`：集成测试直连 service 容器中的 PostgreSQL 18（未设置时集成测试会跳过，CI 中必须设置以保证真实执行）。
- `DOTNET_CLI_TELEMETRY_OPTOUT=1`、`DOTNET_NOLOGO=1`。

### 1.2 .NET SDK 解析

- 优先 `actions/setup-dotnet@v4` + `global-json-file: global.json`（仓库 `global.json` 固定 `11.0.101`，`rollForward: latestPatch`）。
- 若该 SDK 版本在 runner 上不可用，回退步骤安装 `dotnet-version: 11.0.x`。

### 1.3 后端测试为何必须串行执行

`backend` job 对 `tests/*/*.csproj` 逐个执行 `dotnet test <csproj> --no-build --logger trx --results-directory TestResults/<project>`，**不并行**运行多个测试工程。

原因：集成测试工程（`Definition.IntegrationTests`、`BusinessData.IntegrationTests`、`Workflow.IntegrationTests` 等）每个测试都会创建临时数据库并在 `DisposeAsync` 中 `DROP DATABASE ... WITH (FORCE)` 清理。本机实测并发运行全量测试时，多工程同时建库/删库会导致上述集成测试偶发 `DisposeAsync` 删库失败；单工程运行（或串行逐工程运行）全部通过。因此串行是稳定、可复现的门禁方式。

实现细节：脚本遍历 `tests/*/*.csproj`，逐个运行并记录失败；全部工程跑完后若存在任一失败则 `exit 1` 使 job 失败。这样既保持串行，又能在一次 CI 中看到所有工程的完整结果。

### 1.4 安全回归与架构边界测试

BC-FIX-001 ~ BC-FIX-005 新增的安全回归与架构边界测试位于以下测试工程，**随全量串行测试自动执行，无需额外配置或额外 job**：

| 测试工程 | 覆盖文件 |
|---|---|
| `tests/Operation.IntegrationTests` | `Security/ArchitectureBoundaryTests.cs`、`Security/IdempotencySecurityTests.cs`、`Security/IdempotencyMigrationTests.cs`、`Security/RecordAuthorizationSecurityTests.cs`、`Security/BepDefinitionImmutabilityTests.cs` |
| `tests/BusinessData.IntegrationTests` | `Security/BusinessDataSecurityTests.cs` |
| `tests/Query.IntegrationTests` | `Security/QuerySecurityAcceptanceTests.cs` |
| `tests/Workflow.IntegrationTests` | `Security/WorkflowDefinitionImmutabilityTests.cs`、`Acceptance/SystemSchedulingBoundaryTests.cs` |

以上测试依赖 `PG_TEST_CONNECTION_STRING` 直连 PostgreSQL 18；CI 已注入该变量，因此不会被跳过。

---

## 2. 分支保护建议

在仓库 Settings → Branches 为 `master`（及 `main`，若使用）配置分支保护规则：

1. **Require status checks to pass before merging**，必选检查：`merge-gate`（可同时勾选 `backend`、`frontend` 以获得更细的失败定位）。
2. **Require branches to be up to date before merging**，确保合并前基于最新基线重跑门禁。
3. **Require pull request reviews**（至少 1 人）与 **Do not allow bypassing the above settings**。
4. 禁止直接向 `master` 推送（或仅管理员可绕过，且需在验收记录中说明）。

说明：`merge-gate` 使用 `if: always()` 汇总 `backend` 与 `frontend` 结果，任一失败/取消/跳过都会使 `merge-gate` 失败，因此只需将其设为必选检查即可阻止不合规合并（满足 BC-FIX-007-AC-02）。

---

## 3. 本地等价命令

在仓库根目录执行（Windows Git Bash / Linux / macOS 均可；本地需具备 .NET SDK 11.0.101、Node.js 22、PostgreSQL 18 与对应环境变量）：

```bash
# 后端：构建（0 警告 0 错误）
dotnet build LowCodePlatform.sln --no-incremental -v q

# 后端：串行执行全部测试工程（与 CI 等价；需先设置 PG_TEST_CONNECTION_STRING）
export PG_TEST_CONNECTION_STRING="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
for csproj in tests/*/*.csproj; do
  project="$(basename "$csproj" .csproj)"
  dotnet test "$csproj" --no-build --logger trx --results-directory "TestResults/${project}" || exit 1
done

# 前端：安装依赖 + 四项门禁
npm ci --prefix src/frontend
npm --prefix src/frontend run typecheck
npm --prefix src/frontend run lint
npm --prefix src/frontend run test
npm --prefix src/frontend run build
```

PowerShell（Windows）等价测试循环：

```powershell
$env:PG_TEST_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres"
Get-ChildItem tests/*/*.csproj | ForEach-Object {
  $name = $_.BaseName
  dotnet test $_.FullName --no-build --logger trx --results-directory "TestResults/$name"
  if ($LASTEXITCODE -ne 0) { exit 1 }
}
```

---

## 4. 已知限制

1. **真实浏览器 Playwright E2E 尚未接入**：当前前端测试为 `vitest + @vue/test-utils + jsdom`（见 `docs/acceptance/C-acceptance-report.md` 已知限制），CI 的 `frontend` job 仅覆盖 `typecheck`、`lint`、`test`、`build`。后续接入 Playwright 后应新增 `e2e` job，并纳入 `merge-gate` 的 `needs` 与分支保护必选检查。
2. **GitHub Actions 真实运行需推送后确认**：本任务验收以 YAML 语法校验、命令与配置一致性核验为依据；工作流首次真实执行需推送后在仓库 Actions 页面确认（含 `postgres:18` service 健康检查与串行测试耗时）。
3. **集成测试依赖 service 容器**：`PG_TEST_CONNECTION_STRING` 指向 job 内 `postgres:18` service；若 GitHub 托管 runner 的 Docker/service 网络策略变化导致 5432 不可达，需调整 `options` 健康检查或改用本地 PG 安装方式。
4. **无部署/发布步骤**：工作流仅做构建与测试门禁，不包含镜像构建、环境部署、版本发布或任何凭据操作。
5. **缓存键覆盖范围**：NuGet 缓存键基于 `**/*.csproj`、`Directory.Build.props`、`global.json`；若后续引入集中包管理文件（如 `Directory.Packages.props`）需同步加入 `hashFiles`。
