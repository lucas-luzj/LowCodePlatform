# UI 协议 Schema（Contract 1.0.0）

本目录定义 Phase C 的 UI 协议（JSON Schema Draft 2020-12），全部对象节点 `additionalProperties: false`：

| 文件 | 契约 | 说明 |
| --- | --- | --- |
| `ui-definition.schema.json` | `ui-definition/1.0.0` | 可持久化 Page 定义：Page / View / Layout（stack、grid、flex、component）/ Component Reference / Data Binding（BQM query 或只读资源引用）/ Command Binding（operation_id + operation_version）/ Interaction / Presentation / Context |
| `render-plan.schema.json` | `render-plan/1.0.0` | 服务端/编译器校验后的 Render Plan：根布局、已解析组件 registry 引用（pinned ABI/version/hash）、已解析 bindings、interactions 与 diagnostics |
| `component-manifest.schema.json` | `component-manifest/1.0.0` | 组件清单：身份、版本、package_hash、签名、权限、能力、网络访问、数据绑定能力、支持的运行时 ABI、受限 props_schema |
| `component-abi.schema.json` | `component-abi/1.0.0` | 组件 ABI 版本（`1.0`）与受限 prop 类型定义（string/number/integer/boolean/enum/array/object/union） |

安全约束：

- 不允许任意 SQL 字符串：数据绑定只能引用 `query_id + query_version`（BQM query）或 `resource_id`（只读资源）。
- 不允许任意可执行源码：禁止 `sql`、`script`、`js`、`source_code`、`handler`、`implementation`、`eval`、`template`、`expression` 等字段（见 `src/frontend/shared/contracts/validators.ts` 的 `FORBIDDEN_FIELD_NAMES`；诊断项自身的 `code` 字段属于协议字段，不在禁止范围内）。
- 命令绑定只能引用正式 Operation（`operation_id` + `operation_version`），不包含业务写入实现。
- 条件使用受限表达式引用（`expression_id` + 可选 `expression_version`/`arguments`），不接受原始表达式源码。
- 组件 ABI 版本不匹配时拒绝加载（Render Plan 校验 `abi_version === "1.0"`）。

样例位于 `samples/`：

- `*.valid.json`：应通过结构校验。
- `*.invalid-*.json`：应被校验拒绝并产出明确诊断码。

校验实现与自动化测试：`src/frontend/shared/contracts/validators.ts`、`src/frontend/tests/schemas.test.ts`。
