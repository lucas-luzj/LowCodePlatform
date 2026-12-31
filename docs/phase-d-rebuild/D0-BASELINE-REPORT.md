# D0：重建基线报告

**以 `bdcb2d081fd7a7322de9b167cca120c7fd5858db` 为 Phase D 重建基线。基线验证通过；D0 Gate 已于 2026-12-29 由项目负责人书面批准，见 [批准记录](D0-APPROVAL.md)。D1 须先提交并审核 ImplementationPlan 后编码。**

## Git 证据

- 检查时间：2026-12-29 22:17–22:38（UTC+08:00）。远程 `https://github.com/lucas-luzj/LowCodePlatform`；检查时工作区 `main` 无本地改动，HEAD 与远程 `main` 一致。
- `git ls-remote --symref origin HEAD 'refs/heads/*' 'refs/tags/*'`：远程默认分支 `main@bdcb2d0`，另有 `copilot/metadata-driven-platform@baf08a7968aa3e20e46a6779f4ed4c6252d0eeb3`，无远程标签或独立旧 Phase D 分支。`git show -s --format='%H %P %s'` 给出下列父链：

| 历史提交 | 直接父提交 | 结论 |
|---|---|---|
| `c6ada97923bbcf5d4548780535e5d9e9dfb75383`（M1） | `bdcb2d081fd7a7322de9b167cca120c7fd5858db` | 旧 Phase D 首笔提交 |
| `1ed7e6d57308d67bd64b95a63ecd1818c012ff6f`（M2） | `c6ada97923bbcf5d4548780535e5d9e9dfb75383` | 不作为基线 |
| `1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b`（M3） | `1ed7e6d57308d67bd64b95a63ecd1818c012ff6f` | 历史审查线索，[旧 CI](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52446310606) 非重建验收 |
| `0ef1d740aaf16f84b7f2c7c0502e9a0ef443aac2`（回退记录） | `1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b` | `git rev-parse <SHA>^{tree}` 证明其树与候选相同：`151479d8ad67d411592e09911b48431c6dea186f` |

候选恰为当前远程主线，不需要从历史回退提交重建。`git merge-base --is-ancestor` 确认 Wave 2 `6db7ce5` 与 Wave 3–4 `374e933` 均在候选祖先链上，Wave 0–1 `6bdf4fc` 在同链；因此候选未遗漏当前主线的已合并 A/B/C 修复。历史 M3 相对候选还修改了 `StorageMappingResolver.cs`，这是 Phase D 期间的变更，不是 D 前已合并修复；不得单独复用，索引/映射要求在正式上游审批后验证。

本地 `refs/heads/phase-d-rebuild` **已存在**，起点和当前 tip 均为候选 SHA；远端同名分支未发现。`git worktree list --porcelain` 显示该分支关联 `D:\lucas-2026\LowCodePlatform-baseline-bdcb2d0`，目录缺失，Git 标记为 `prunable`。未重复建分支、未切换、未清理该登记；报告保存在当前工作区。三个旧提交及回退提交本地可读，但不在已列出的本地分支/标签中；未创建、删除或推送归档引用，持久归档见[风险清单](risks/D0-OPEN-ISSUES.md)。

## A/B/C 完整性与验证记录

候选含 `LowCodePlatform.sln`、六个后台业务模块、C 前端/设计器及独立 `e2e` 包。协议含 Definition/BusinessData/Authorization/BQM/Operation/BEP/Workflow/UI 1.0.0（Operation 幂等增补见 [`operation-contract-idempotency-amendment.md`](../contracts/operation-contract-idempotency-amendment.md)）；Schema/接口/现有测试定位见[架构核查](D0-ARCHITECTURE-ASSESSMENT.md)。Git 树上迁移 `001`–`010` 连续，不含历史 D 的 `011_business_module.sql`。当前上游验证并不表示 D 的权限、发布快照或聚合写契约已具备。

本地为 Windows、.NET SDK 11.0.101（目标 `net10.0`）、Node 26.15.0/npm 12.2.3、实际 PostgreSQL 服务 18.7 与已安装 Chromium。本地验证的可复核证据以远程 [Run 52536625809](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52536625809) 的 job 日志与 `backend-test-results` TRX 工件为准；远程 [Run 52536625809](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52536625809) 的 `headSha` 精确匹配候选，2026-12-29 14:01:55–14:06:32 UTC，Ubuntu runner、Node 22、PostgreSQL 18 service；四个 job（`backend`、`frontend`、`e2e`、`merge-gate`）均成功。

> **证据归档说明（2026-12-31 审核整改）**：下表提到的 `files/` 下 `d0-*.log` 为会话临时日志，**未随仓库提交、其他 Agent 无法直接复核**；保留文件名仅作当时记录。可复核证据以 CI Run 的 job 日志、`backend-test-results` TRX 工件及本报告链接为准；如需本地复现，按各测试工程命令在真实 PostgreSQL 18 上重跑。

| 验证项 | 命令、环境与执行时间（UTC+08:00） | 结果与证据 |
|---|---|---|
| 后端构建 | `dotnet build LowCodePlatform.sln --no-incremental -v q`，本地，22:20 起 | **通过**，0 错误、0 警告；`d0-backend-build.log`、[CI backend](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52536625809/job/162543438915) |
| 后端单元/契约 | 对 `tests` 下 `*.UnitTests.csproj` / `*.ContractTests.csproj` 逐工程 `dotnet test <csproj> --no-build`，本地 22:23:07–22:23:19 | **通过**，7 工程，1538 通过、0 失败/跳过；`d0-*.UnitTests.log`、`d0-Definition.ContractTests.log`，CI TRX 同数 |
| 真实 PostgreSQL 集成 | 使用本地环回测试连接，对 `*.IntegrationTests.csproj` 串行 `dotnet test <csproj> --no-build`，22:26–22:35 | **通过**：BusinessData 74，Definition 73，Operation 89，Query 53，Ui 14，Workflow 42；共 345 通过、0 失败/跳过。`d0-*.IntegrationTests.log`、CI `backend-test-results` 的逐工程 TRX |
| 前端类型、lint、单测、构建 | `npm --prefix src\frontend run typecheck` / `lint` / `test` / `build`，本地 22:20:44–22:21:16 | **全通过**，36 文件、333 测试；Vite 主 chunk >500 kB 提示非阻断。`d0-frontend-*.log`、[CI frontend](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52536625809/job/162543438837) |
| 迁移与重放 | 本地真实 PG 18.7：随机空库应用 `001`–`009` 后升级 `010`，再次按序应用 `001`–`010`，检查六个边界代表对象，22:38:00–22:38:01 | **通过**，移除本次独立临时库；`d0-migration-replay.log`。E2E 另在独立空库应用全量。未在生产或带真实数据的数据库执行。 |
| Playwright E2E | `node e2e\scripts\run-e2e.mjs`，本地 22:35–22:36，真实 PostgreSQL、Platform.Api、Vite、Chromium | **4/4 通过**，PC 工作台、审批推进、拒绝及无写入、Mobile；runner 21.0 秒，完成 API/Vite 和临时库清理；`d0-e2e.log`、[CI e2e](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52536625809/job/162543438295) 的真实 E2E 步骤成功 |

复现用同一 SHA，按 [`global.json`](../../global.json)、[`ci.yml`](../../.github/workflows/ci.yml) 准备 SDK、锁文件依赖、Node 22 和 PostgreSQL 18；测试连接只允许指向可创建/删除随机库的测试实例。先构建，再串行执行后端工程，运行前端四项门禁，最后运行 `e2e` runner。现有 `scripts/init-dev-db.ps1` 只涵盖 `001`–`005`，不用于证明完整迁移。首轮本地连接预检未接受外层 `ConnectionString=`，只在执行进程内按原值规范化并验证环回后复跑，未修改机器环境或仓库设置。远程 E2E 原始日志下载网络失败；使用 GitHub job/step 元数据与独立本地 4/4 证据，未把日志下载失败当测试失败或宣称读取了远程日志。

**未执行**：Phase D 销售订单模块 E2E、历史 v1/v2 纯读、模块逐动作授权、聚合 Operation 与派生权限的 Phase D 用例（候选没有 D 实现）；带业务数据的生产升级、分支保护设置有效性。相关风险、协议提案与停门条件见[风险清单](risks/D0-OPEN-ISSUES.md)及[验收计划](D0-TEST-AND-CI-PLAN.md)。
