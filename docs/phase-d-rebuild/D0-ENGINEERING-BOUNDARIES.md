# D0：D1–D6 工程与阶段分工

以下目录、构建入口均为**提案**，本阶段不创建工程骨架或接口。由技术负责人确认 [ADR](adr/D-ADR-001-module-definition-platform-definition.md)、[PCR](risks/D0-OPEN-ISSUES.md) 和未决问题后，再逐 Gate 冻结和实施；不沿用历史 M1/M2/M3 的阶段编号。

| Gate / 所有者 | 拟建工程或目录 / 独立构建 | 公开交付与范围 | 启动前置 / 独立验收 |
|---|---|---|---|
| D1 契约 | `definitions/schemas/business-module`；`src/backend/Modules/BusinessModule/BusinessModule.Contracts`；TypeScript DTO 由权威定义生成或经一致性校验 | 模块、发布快照、错误、动作/版本、OpenAPI、契约向量、兼容声明；不含运行时和存储 | D0 书面批准；冻结能力白名单，对尚无接口的能力不得承诺可用；Schema 正反样例、跨端一致性/兼容 |
| D2 定义引擎 | `BusinessModule.Definition`、`BusinessModule.Definition.Infrastructure`，各自 `.csproj`；自己的 PostgreSQL 模块元数据迁移 | 草稿、校验、确定性编译、不可变版本、发布 job 与发布快照读取端口；只通过批准端口供给上游 | D1 已冻结，管理授权与供给/激活 PCR 已批准并提供能力；真实 PG 测试原子性、锁、重试、失效恢复 |
| D3 运行时 | `BusinessModule.Runtime` 独立 `.csproj`；组装留在宿主 | 取发布快照、A3 + BQM 查询、Operation 写和 BEP/Workflow 正式编排；模块 View 交给 C；只读版本无写依赖 | D2 快照可用；版本解析、父记录/聚合写、字段权限适配经验证；真实 SQL 测试注入的范围与回滚，运行时不直写 |
| D4 数据设计器 | `src/frontend/packages/business-module-data-designer`，拟用 npm workspace 独立 typecheck/build/test | 实体、字段、关系、计算字段定义及导入导出；统一类型目录；输出 D1 契约 | D1 冻结、D2 校验/类型目录可用时接线；用同一正反向量比对客户端和服务端，绕开客户端也必须拒绝无效定义 |
| D5 UI 设计器 | `src/frontend/packages/business-module-ui-designer`，拟用 npm workspace 独立 typecheck/build/test | 列表/搜索/表单/详情、动作、PC/Mobile 布局；通过 C 公共编译和宿主预览 | D1 和 C 编译入口冻结；D2 已发布工件、D3 运行端可用；相同工件的 RenderPlan 与可交互行为比对 |
| D6 独立验证 | `tests/BusinessModule.ContractTests`、`.ArchitectureTests`、`.IntegrationTests` 与 `e2e/tests` Phase D 用例；不成为生产依赖 | 单表与销售订单主从、负向授权、历史纯读、发布故障/并发、真实 PostgreSQL 与双视口证据 | QA 可从 D1 编写向量，完整验收依赖 D2–D5；只审公共边界，不修改断言绕开失败 |

每个执行人从[模板](agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md)提交自己的计划，列出权威契约版本、文件范围、测试和依赖。主控先审核，再允许范围内编码。所有阶段通过冻结 Schema、OpenAPI、公开接口、ADR、测试或 PCR 协作，不以聊天约定替代版本化契约。

合并顺序 D1 → D2 → D3；D4/D5 可在各自契约与计划获准后独立开发，不得以假持久化或第二套 Runtime 替代集成。每个变更与 Gate 对应报告绑定真实提交、日志和测试。D0 完成材料交付后停止，不自动进入 D1。
