# BC-FIX-007B 真实浏览器 E2E 实施报告

## 1. 范围与事实

- 工程：`e2e/` 独立锁定 `@playwright/test`、`pg`、TypeScript。
- 真实依赖：Chromium + 真实 `Platform.Api` + 真实 PostgreSQL 18。
- 禁止事项：未使用 Mock/Stub 后端、未使用内存数据库、未修改后端/迁移/tests。
- 运行入口：`node e2e/scripts/run-e2e.mjs`。

## 2. 实现

`run-e2e.mjs` 创建随机库，校验并顺序执行 001–009 后再执行仓库中更高编号迁移
（当前 010），启动真实 API 和 Vite，
通过 HTTP/SQL 建立 sales-demo 定义、部门、三类业务身份、访问策略、业务记录、
已发布 Operation、UI Definition 和审批实例。runner 使用 `finally` 停止子进程、
终止数据库连接、强制删除临时库。

`src/frontend/src/app-shell/App.vue` 增加仅 `VITE_E2E=1` 出现的身份入口；API Key
与有效部门保存在当前页面会话的响应式状态中，注入所有 app-shell API 请求。API Key 使用
后端契约支持的 `Authorization: Bearer`，不再通过不匹配的 `X-Api-Key`。
`vite.config.ts` 为 dev/preview 增加 `/api` 代理，避免依赖后端 CORS。

`.github/workflows/ci.yml` 包含 backend、frontend、e2e、merge-gate；e2e 使用
`postgres:18` service 与 Chromium，merge-gate 的 `needs` 和结果判断包含 e2e。
workflow 不读取 secrets。

## 3. 覆盖

| 场景 | 断言 |
|---|---|
| PC | 身份/部门、已保存模块、真实 API Record 创建、列表和正式 Operation；幂等重复返回 replay，SQL 只有一条执行记录 |
| 审批 | 未认领先完成返回 409 且 task/instance 快照不变；经理认领并提交 `decision=approved` 后二者完成 |
| 禁止副作用 | outsider 读取、PATCH、Operation、认领均返回 403；记录、执行计数和工作流状态不变 |
| Mobile | 390px 视口切换为卡片并通过正式 Operation 成功 |

重复边界由本套件幂等 replay，以及既有
`Operation.IntegrationTests/Security/IdempotencySecurityTests.cs` 并发测试共同覆盖。

## 4. 本地真实结果

在当前共享工作区以普通非跳过入口执行：

- `node e2e/scripts/run-e2e.mjs`：**4/4 Playwright 通过**；测试阶段 4.6s，
  runner 总耗时 24.1s；runner 内 `Platform.Api` 构建 **0 警告 / 0 错误**。
- 临时库为随机 `lowcode_e2e_*`；runner 输出已 `Dropped temporary database`，
  运行结束后查询残留数为 **0**。
- `Platform.Api` 与 Vite 均在 finally 中停止；运行结束后无本次 runner 子进程残留。

GitHub Actions **未运行**；上述结果仅为本地真实 PG 18 + Chromium + Platform.Api
等价验证。

其他本地门禁：

- `npm --prefix src/frontend run typecheck`：通过；
- `npm --prefix src/frontend run lint`：通过；
- `npm --prefix src/frontend run test`：**36 文件 / 333 测试通过**；
- `npm --prefix src/frontend run build`：通过（仅 chunk >500 kB 的非阻断提示）；
- `dotnet build LowCodePlatform.sln --no-incremental -v q`：**0 警告 / 0 错误**；
- YAML/Node 脚本校验与 `git diff --check`：通过。

## 5. 验证边界

- GitHub Actions 是否在托管 runner 成功运行必须以推送后的日志为准；当前工作区只
  进行本地等价验证。
- E2E 是关键业务烟雾切片，不替代 backend 全量单元/集成/架构测试。
