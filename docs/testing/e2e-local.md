# 本地真实浏览器 E2E

## 前置条件

- .NET SDK 11.0.101（遵守 `global.json`）
- Node.js 22
- PostgreSQL 18，连接用户可创建和删除数据库
- Playwright Chromium

设置真实 PostgreSQL 管理连接，连接串不得提交：

```powershell
$env:PG_TEST_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME"
```

## 首次安装与运行

```powershell
cd e2e
npm ci
npx playwright install chromium
cd ..
node e2e/scripts/run-e2e.mjs
```

`node e2e/scripts/run-e2e.mjs` 是唯一运行入口，并依次：

1. 创建随机的 `lowcode_e2e_*` 数据库；
2. 顺序执行仓库当前迁移（至少包含必需的 001–009；当前也包含 010）；
3. 构建并启动真实 `Platform.Api`；
4. 通过 HTTP/SQL 导入定义、发布模块/Operation/Workflow，建立身份、部门、
   授权策略、业务记录和审批任务；
5. 以 `VITE_E2E=1` 启动 Vite，通过 `/api` 代理访问后端；
6. 运行真实 Chromium Playwright PC/移动测试；
7. 无论成功或失败都停止 Vite/API、终止数据库连接并
   `DROP DATABASE ... WITH (FORCE)`。

## 测试切片

- PC：VITE_E2E 专用身份入口、有效部门、已保存模块、浏览器发起真实 Record
  创建、列表交互、正式 Operation；幂等重复只产生一次副作用。
- 审批：非法完成先返回 409 且状态不变；合法用户认领并完成后实例终止。
- 拒绝：outsider 的读取、修改、Operation 和任务认领均返回 403，SQL 快照证明
  记录、执行记录和工作流状态无副作用。
- Mobile：390px 视口验证卡片呈现与 Operation 交互。

## 故障排查

- 数据库连接失败：确认服务运行、账号可创建/删除库，并检查
  `PG_TEST_CONNECTION_STRING`。
- API 启动失败：runner 输出 `[api]` 日志并仍执行清理。
- 浏览器失败：查看 `e2e/test-results` 截图和 trace。
- 残留检查：

```sql
SELECT datname FROM pg_database WHERE datname LIKE 'lowcode_e2e_%';
```

`VITE_E2E` 身份 UI 仅在测试构建出现。生产构建未设置变量时保持原行为；
app-shell 将 API Key 注入后端契约支持的 `Authorization: Bearer`，不再通过
不匹配的 `X-Api-Key`。
