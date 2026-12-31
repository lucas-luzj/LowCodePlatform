# D-ADR-006：统一 Field Type Registry

**已采纳（随 D0 于 2026-12-29 批准）；依赖的上游能力在对应 PCR 交付前不得实现或启用。** 负责人：Definition、BDM、BQM、C、D1/D4；依赖 [PCR-004](../protocol-changes/PCR-004-c-ui-and-field-registry.md)。

**决策。** 扩展上游 Registry 的正式只读类型描述出口，不复制 `enum`、后端 `switch`、前端固定数组三单。按 `type_id + version` 标识类型；描述符包含值/配置 Schema、可用默认值能力、服务端校验引用、BDM 存储/迁移能力、可过滤/可排序/可聚合用途，以及 C 组件和 ABI/版本映射。生成权威可发布类型白名单与客户端目录，服务端发布再验证能力组合；前端依据同一描述符工作。

默认值按类型校验，服务端只接收允许的字面量或受控默认规则，留在 Operation/存储契约内，不执行用户代码。映射/转换由 BDM 决定，索引/查询由上游正式能力决定，字段的 UI 映射不能扩大这些能力。类型描述与工件版本同时固定；新增类型作为兼容增补，值类型、精度或存储变更要新版本、显式迁移、数据回填和兼容测试；未知/不可用类型拒绝发布。

**证据。** `Definition.Domain/FieldTypes/IFieldTypeDefinition.cs` 已公开 `TypeId/Version/IsDefinedOnly/GetValueSchema/ValidateValue/ValidateTypeConfig`；`DefaultFieldTypeRegistry` 由 `Program.cs` 组成，`StorageMappingResolver` 使用它；`field.schema.json` 另含类型枚举。没有查到将类型、存储、查询和 C 组件能力统一发布给 D 的正式目录。公开 CLR 类型不代表可将上游 Domain 当 D 依赖。

**替代与验证。** D 自建 registry 或放开任意第三方类型都会产生漂移或安全边界缺口；首版只取上游正式白名单中具备实际能力的类型。新增扩展必须受审、明确来源与服务器验证，不加载任意用户实现。中高风险、需上游；测试目录与 Schema 差分、未知类型、客户端/服务端同向量、默认值/精度/索引映射、类型升级与回滚。
