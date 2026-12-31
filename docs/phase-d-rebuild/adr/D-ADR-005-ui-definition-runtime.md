# D-ADR-005：统一 UI Definition 与 C Runtime

**已采纳（随 D0 于 2026-12-29 批准）；依赖的上游能力在对应 PCR 交付前不得实现或启用。** 负责人：C、D1–D3、D5；依赖 [PCR-004](../protocol-changes/PCR-004-c-ui-and-field-registry.md)。

**决策。** 设计器编辑 D1 领域视图，保存时编译为原有 `UiDefinition`，不同时维护可独立编辑的两份权威对象。列表、详情和搜索映射成 C View、布局/插槽、Registry 组件及 BQM/受控只读绑定；表单控件由 Registry 提供，提交和业务动作映射成 C interaction 对固定版本 Operation。搜索只提交允许的 BQM 参数。组件、属性、可见/只读/禁用条件引用已批准类型与表达式，由后端处理写与数据权限，不把隐藏按钮当安全门。移动端和 PC 用同一逻辑 View 的断点覆盖定义，不复制业务规则。表达方式超出 C 能力时拒绝发布或走 PCR，禁止私有扩展字段作为旁路。

**完整目标链路。** 模块 View → 确定性编译与 C Schema/服务器校验 → 发布快照绑定 `UiDefinition` → A3 授权只读取工件 → C 页宿主/正式编译器 → 响应式 RenderPlan → `RenderPlanRenderer` 与 C adapters。设计预览走同一编译/组件解析/渲染；运行态的业务写不在草稿预览执行。可用固定预览数据验证展示，正式 E2E 必须使用真实 API/数据库。

**证据与兼容性。** `RuntimePageHost` 使用 `compileRuntimePlan`；`PreviewPanel` 使用 `compileToRenderPlan`，两者共享渲染器，不等同于编译一致。基线 C store 是按 `base_revision` 更新的管理存储；D 用未经修改的 C Schema 并增加批准的已发布只读入口，不复制渲染、覆盖管理草稿或改变旧页面读取语义。D 表单未配置正式 Operation 时必须拒绝，不走宿主的旧 `RecordApiAdapter` 写入。首版只开放可信内置组件；自定义组件只可经 C 的审核和 verifier，默认不允许外部加载。

**替代方案。** 直接编辑纯 `UiDefinition` 会丢失可编辑模块语义；嵌入第二套表单渲染器无法证明一致。必要时在正式 C 扩展入口补缺，不去引用内部 Vue 文件替代公开 API。

**验收。** 中高风险，需 C 协作。相同输入比较 PC/Mobile RenderPlan、组件/属性/动作；真实浏览器从 D 设计、保存、发布到 C 正式渲染、授权 BQM 查询及 Operation 提交，验证未知组件、权限拒绝和错误可见。
