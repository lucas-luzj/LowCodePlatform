# ADR-003：采用 JSON Schema Draft 2020-12 离线校验与 .NET SDK 11 + net10.0

- **状态**：已采纳（基线）
- **决策**：
  1. 核心定义契约（Application/Entity/Field/Relationship）统一使用 JSON Schema Draft 2020-12，`additionalProperties: false`，扩展仅通过显式 `extensions` 对象开放；`schema_version` 锁定 `1.0.0`。
  2. 开发机安装 `.NET SDK 11.0.101`，同时存在 `net10.0`（10.0.16）和 `net11.0`（11.0.1）运行时。目标框架锁定 `net10.0`（对齐文档 .NET 10 LTS 基线），`global.json` 固定 `11.0.101`（`rollForward: latestPatch`）。
- **后果**：跨语言契约独立于 C# 类型；NuGet 生态与 LTS 保持一致；启用 `TreatWarningsAsErrors=true`。
