# 16｜协议优先架构与多 AI Agent 协同开发规范

## 目标与关键纠偏
先定义系统间语义协议，再让不同团队/Agent 独立实现。协议边界不等于网络边界；独立工程不等于微服务。第一阶段可独立仓库/包/CI，集成为模块化单体。

## 工程划分建议
1. Platform Foundation；
2. Identity & Authorization；
3. Definition & Compiler；
4. Business Data Runtime；
5. Query Runtime；
6. Operation & Workflow Runtime；
7. Event & Integration Runtime；
8. Application Experience（UI、Designer、Workspace）；
9. AI Assistant。
另设 Protocol Repository、SDK、Conformance Test Suite、Demo Application 横向资产。不要机械地一逻辑模块一服务。

## 工程声明
每个工程声明 Owner、责任范围、owned data/schema、public/consumed contracts、禁止依赖、事务所有权、错误语义、安全、版本兼容、构建/测试命令和集成场景。

## 协议目录
Identity & Execution Context；Authorization Decision；Definition；Storage Mapping/Data Runtime；BQM Query；Operation/BEP；Rule/Expression；Domain/Integration Event；UI Runtime；Application Lifecycle；Integration/Connector；Error/Diagnostic；Extension Component ABI。

每份协议定义 Provider、Consumer、Schema、语义、错误、幂等、并发、事务、安全、版本兼容和 Contract Tests。

## 版本治理
采用 MAJOR.MINOR.PATCH。PATCH 不改语义；MINOR 向后兼容增加；MAJOR 破坏性变更。schema_version、API Version、Runtime ABI 分开。Stable 契约修改需 Proposal，由 Protocol Owner 和受影响方评审。兼容性由自动化检查。

## 跨语言契约
不得共享语言专属 ORM Model、程序集 ABI 或内部类。提供 JSON Schema、OpenAPI/事件 Schema、正常/边界/错误样例、兼容规则和语言无关 Conformance Tests。

## 多 Agent 流程
主控 Agent 选择任务和确认契约 → 任务 Agent 获取限定上下文 → 输出计划 → 独立分支/Worktree 实施 → 不得修改未授权契约 → 本地测试 → Change Manifest → 集成测试 → 修复 → 合并和更新状态。

## Agent Task Package
```yaml
task_id: DATA-012
title: Implement record optimistic concurrency
owner_engineering: business-data-runtime
base_contract_revision: data-runtime/1.0.0
scope:
  allowed_paths: [src/business-data/**, tests/business-data/**]
  forbidden_changes: [contracts/**, src/authorization/**]
deliverables: [implementation, tests, change-manifest]
acceptance:
  - missing-if-match-returns-428
  - version-conflict-returns-409
  - no-lost-update
```

## 独立工程模板
```text
engineering-project/
  README.md
  project-manifest.yaml
  contracts/
  src/
  tests/
  docs/
  tasks/
  build/
  deployment/
```
Manifest 声明 project_id、owner、version、runtime、public_contracts、consumed_contracts、owned_data、build_command、test_command、dependency_policy。

## 并行边界
适合并行：Stable Contract 下 Provider/Consumer 实现、独立测试、文档、UI 探索。不适合并行：未定稿共享协议、同一表结构、同一事务边界和互相依赖的状态语义。

## 第一轮互操作验证
至少 .NET Definition Provider + TypeScript Consumer，验证 JSON Schema、Decimal 字符串、Null/Missing、错误码、API 兼容和 Contract Tests；随后增加 Java Conformance Consumer，证明协议不依赖 C#。

## 纵向门禁
销售订单链路必须贯通 Definition → Data → BQM → Authorization → Operation → Event → UI → Lifecycle。每个工程独立完成不代表平台完成。
