# PCR-004：C 已发布页面接线与统一类型目录

**提案，未批准。** 所有者：C、Definition、BDM、BQM；影响 D1/D2/D4/D5/D6。阻塞：`BLOCKED: CONTRACT_UNDEFINED`。

- **现状和缺口**：`UiDefinitionStore` 管理端以 `base_revision` 更新内容；`PreviewPanel` 和 `RuntimePageHost` 使用不同入口编译。Definition 有 `IFieldTypeRegistry` 的进程内类型校验，未找到正式目录能同时表达 BDM/BQM 能力和 C 组件映射。
- **业务场景**：设计人员选可读写、可筛选的金额字段并预览 PC/Mobile；发布后老版本按固定 Registry/C 版本继续读取，普通用户只访问许可的已发布 UI，不读取草稿。
- **建议变更**：发布端提供精确版本、A3 管控的只读 C 工件；统一官方编译与渲染入口；开放只读版本化 Field Type 描述目录，由上游生成或一致性校验，包含类型、值/配置、存储、查询和 C widget 能力。
- **替代与兼容**：不覆盖现有 C 草稿存储或复制渲染器；旧 `UiDefinition` 保持兼容且权威 Schema 不擅改。只增加获批准的能力和版本；不支持的类型/组件与老草稿导入显式诊断。
- **向量**：D View→C 编译→真实宿主 PC/Mobile，同工件比较预览/生产 RenderPlan 及动作；普通/设计主体各走正确读取面；无 Operation 的 D 表单显式失败且不回落到直写；未知 ABI/类型/组件及任意表达式被拒；历史版本 Registry 映射不漂移。
