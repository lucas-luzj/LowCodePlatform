# D0：风险、阻塞与审批清单

结论：`bdcb2d081fd7a7322de9b167cca120c7fd5858db` 的上游构建、真实测试与迁移证据齐备；**D0 已批准**（[批准记录](../D0-APPROVAL.md)），下表“阶段签字”一项关闭，其余阻塞仍有效。以下不阻止继续审查 D0 文档，但在相关问题解决前不得实现或宣称相关 D 能力可用。

| 阻塞及级别 | 发现位置、证据与已尝试 | 影响、负责人与解除条件 |
|---|---|---|
| `BLOCKED: SECURITY_BOUNDARY_UNCLEAR` · 高 · 需上游 | 对照 `Program.cs`、`AdminIdentity`、`DefinitionEndpoints` / `PackageImportEndpoints` 与 A3 合同；认证和审计标识不证明模块管理授权。BQM `EnsureFieldReadable` 不等同于派生/聚合用途许可。只做代码与已有测试证据检查，未执行新的越权请求。 | A3/BQM 负责人批准 [PCR-001](../protocol-changes/PCR-001-authorization-and-query.md)，补齐逐动作、父记录和字段用途证明。未解决不得开放管理、派生/聚合等相关路径。 |
| `BLOCKED: CONTRACT_UNDEFINED` · 高 · 需上游 | Definition 包导入实现、`RecordIdentityResolver`、`StorageMappingResolver` 的当前版本/可写解析已核查；历史 M3 的读取供给路径仅作对照，未用旧实现作为基线。 | Definition/BDM/BQM 批准 [PCR-002](../protocol-changes/PCR-002-definition-publication.md)；精确绑定、分阶段留存、共用激活点与历史纯读上游契约。未解决不得发布或运行历史数据读取。 |
| `BLOCKED: PROTOCOL_CHANGE_REQUIRED` · 高 · 需上游 | 核对 `operation-definition.schema.json`、`OperationRuntime`、数据层聚合及流程接口；目标只有单记录更新，事务不能由 D 拼装。 | Operation/BDM/Workflow 审批 [PCR-003](../protocol-changes/PCR-003-operation-aggregate-write.md)。无原子聚合、父子鉴权及旧直写入口管控，D3 写能力不得开发或启用。 |
| `BLOCKED: CONTRACT_UNDEFINED` · 中高 · 需上游 | 查 C store、`compileRuntimePlan`/`compileToRenderPlan`、默认字段类型 Registry 及 Schema；现有上游 C 浏览器通过不能证明 D 使用统一编译链。 | C/Definition 审批 [PCR-004](../protocol-changes/PCR-004-c-ui-and-field-registry.md)；明确组件信任、只读版本与类型发现。未解决不得用第二套 Registry 或渲染器作为替代。 |
| 基线与历史归档 · 中 · 无需改上游契约 | 已核实本地 `phase-d-rebuild` 指向候选，但登记的工作树目录不存在；旧 M1–M3 对象本地可读，不在已列出的分支/标签中。没有修改登记或共享历史。 | 负责人在选定工作区恢复/清理相应登记，另行批准可追溯的历史归档引用；不阻止基线取证或材料审查。 |
| 发布范围裁定 · 已关闭 | ADR 建议一级父子和同一关系的反向导航；`query`/`stored` 计算、独立 `many_to_one` 写与复杂基数不在首个可发布范围，复杂模式没有基线闭环。 | 已由 [D0 批准](../D0-APPROVAL.md) 确定首个可发布范围。D1 契约须在 Schema 层拒绝范围外的关系与计算模式；若以后纳入，先验收相应 PCR。 |
| 阶段签字 · 已关闭 | D0 材料、基线证据和风险已记录；[D0–D6 责任和前置](../D0-ENGINEERING-BOUNDARIES.md)与[测试门禁](../D0-TEST-AND-CI-PLAN.md)已随 D0 采纳。 | 项目负责人已于 2026-12-29 书面批准基线和 D0（[批准记录](../D0-APPROVAL.md)）。PCR 所有者在上游立项时确认；后续仍需逐 Gate 批准，D1 须先提交 ImplementationPlan。 |
