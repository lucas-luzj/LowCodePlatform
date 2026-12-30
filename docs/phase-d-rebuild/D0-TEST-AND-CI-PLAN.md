# D0：测试与 CI 门禁计划

已运行的是[基线报告](D0-BASELINE-REPORT.md)中的 A/B/C 门禁。以下 D 专用检查**未实现、未执行**。命令中的 D 工程名为拟建目标；不得把同名上游用例或 Mock 当作 D 验收。

| 门禁 | 放置与可执行方式（获准后建设） | 必须证明 |
|---|---|---|
| 工程依赖、内部引用 | `backend` 增 `dotnet test tests/BusinessModule.ArchitectureTests`；前端 `npm --prefix src/frontend run lint` 增导入白名单 | 按 [依赖矩阵](D0-DEPENDENCY-MATRIX.md) 对照 `.csproj` 直接/传递依赖、编译程序集与命名空间，检查 TS 实际 import、无循环、无对上游内部库/私表的访问。例外须经 D0 审查。 |
| Schema、OpenAPI、兼容性 | `dotnet test tests/BusinessModule.ContractTests`，前端运行生成/差异检查及 Vitest 合约向量；测试宿主读取 `/openapi/v1.json` | 正负向量在 Schema、C#、TypeScript 一致；枚举、错误码、授权文档、版本字段及实际状态码一致；N-1 客户端兼容或版本化迁移，拒绝无批准的破坏性差分。 |
| 迁移与版本不可变 | `backend` 使用 PostgreSQL 18，串行 `dotnet test tests/BusinessModule.IntegrationTests` | 从空库和上个批准基线升级、重放、约束验证；真实影响/回滚与恢复策略独立审查；发布工件不可修改，即使草稿或 Registry 更新。 |
| 定义执行安全 | 契约工程执行否定型 AST/组件/绑定向量；架构工程检查动态 SQL、脚本入口与 SQL 所有权 | 拒绝任意 SQL/脚本、无信任来源组件、超深/循环/复杂度越界；人工核对合法 SQL 路径和 C 注册职责，不把字符串扫描当完整安全证明。 |
| 真实授权 | 串行 PostgreSQL 集成，真实 Platform.Api 请求及 A3 策略 | 未认证/普通用户/服务/管理角色，对创建、修改、校验、发布、草稿、历史逐项断言；父子、租户、部门、归属、字段及计算/聚合/导出范围；业务拒绝无数据副作用。 |
| 并发、写入与恢复 | PostgreSQL 集成，多连接/多个 worker，受控故障注入；Operation/Worker 端到端检查 | 一次聚合变更的授权、审计、幂等、并发、业务拒绝、事务回滚；供给任务单重或可安全复用、崩溃重启及激活竞争，无半发布。 |
| 历史纯读 | PostgreSQL 集成，必要时从真实 HTTP 发起多个版本读取，DB 快照前后比较 | v1 → v2 → v1 读 → v2 读；读不改指针、工件、映射、job、供给审计；并发、故障恢复、未授权历史读；不能依赖惰性创建。 |
| 前端单测与预览 | `frontend` 保留 `npm --prefix src/frontend run typecheck` / `lint` / `test` / `build` | 设计器只输出权威契约、因权限禁用的组件表示、统一类型目录、PC/Mobile RenderPlan 的预览/生产一致性；Mock 只限前端局部行为。 |
| Playwright / D6 | `e2e` 保留 `node e2e/scripts/run-e2e.mjs`，新增 D spec；真实 PostgreSQL、API、浏览器 | 单表与销售订单父子；定义→校验→v1→v2→历史读；通过 C 宿主渲染列表/搜索/表单/详情，PC 与 Mobile 均写入 Operation；独立主体验证授权及零副作用，UI 上不能以硬编码订单模型通过。 |

CI 接入当前 `backend`/`frontend`/`e2e` 与 `merge-gate`，不替换现有 A/B/C 用例。准备好 D 所需工程时显式枚举必跑测试与工件；失败、取消、跳过、缺失报告或缺少真实测试库应使门禁失败。若改为新 job，将其加入 `merge-gate.needs` 和汇总。GitHub 分支保护和书面审批由项目负责人核实，CI 全绿不自动批准下一阶段。变更冻结契约需附 PCR、迁移/兼容证据和独立审查。

报告每一项记录：**名称 / Gate / SHA / 环境版本 / 命令 / 执行时间 / 通过、失败或未执行 / 失败摘要 / 产物链接**。保留 TRX、Playwright trace、迁移与并发故障记录；用业务断言与独立证据判断结果，不能以测试数量或截图替代。
