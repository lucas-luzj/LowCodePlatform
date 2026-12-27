# 03｜业务定义系统（BDM）

## 职责
BDM 是业务语义权威仓库，定义对象、字段、关系、约束、行为、状态和事件。它不直接执行数据库读写，也不负责页面布局细节。

## 六个语义层
1. 业务概念：Domain、Entity、Field、ValueType、Relationship、Aggregate；
2. 业务约束：Invariant、Validation、Expression、Decision、Policy；
3. 业务行为：Command、Operation、StateMachine、Event、Query；
4. 业务过程：Workflow、Trigger、Schedule、Task、Saga、Integration；
5. 交互呈现：View、Page、Form、List、Dashboard、Interaction；
6. 治理发布：Permission、Version、Dependency、Audit、Release、Migration、Extension。

## 核心对象和字段
Entity 有身份和生命周期；Value Object 由值决定意义；Relationship 表示对象关系；Aggregate 是一致性边界；Domain 是业务边界上下文。字段定义包含 identity、display、type、constraint、semantic、source、storage、security、lifecycle。

## 类型体系
基础类型 string/integer/decimal/boolean/date/datetime/uuid/enum；业务类型 Money、Quantity、Address、UserRef、DepartmentRef、Phone、Email、FileRef；复合类型 Object、Array、Collection、Reference、MasterDetail。Money 声明币种、精度、舍入；Quantity 声明单位、精度、换算。

扩展字段类型必须提供 type_id/version/display_name/value_schema/storage_mapping/validation_rules/designer_component/runtime_component/display_component/query_capabilities/serialization/migration_strategy/security_metadata。

## 关系
支持 one_to_one、one_to_many、many_to_one、many_to_many。主从明细仍是独立 Entity。建议一对多由子记录 Reference 字段作为唯一关系事实；多对多使用 junction Entity 或受控关系表。定义端点、基数、映射字段、所有权、删除策略和完整性；默认 Restrict。

## 行为与状态
Operation 声明输入、前置条件、授权、效果、状态转换、事务策略、领域事件、审计、失败和补偿。StateMachine 只定义合法状态和转换，不承担复杂流程。业务状态、流程实例状态、审批任务状态分开。

Domain Event 是已发生业务事实，不能把任意数据库字段变化直接视为事件。

## 版本与编译
定义包括 definition_id、definition_type、schema_version、definition_version、application_id、content、content_hash、status。编译链：Schema Validation → Semantic Binding → Dependency Analysis → Constraint Check → Simulation → Runtime Plan → Publish。产物包括 Entity Schema、Relationship Index、Expression/Invariant/Permission/Operation/StateMachine/Workflow/View Plan 和 Dependency Manifest。

## AI 修改
AI 仅提交增量 Change Set，含 base_revision、目标定义、操作、变更路径、内容和理由。经校验、仿真和用户确认后提交；禁止无范围重生成整套应用。

## 验收
定义跨语言可解析；引用使用稳定 ID；Schema 与语义校验分离；发布版本不可变；缺失引用、类型不兼容和循环依赖有路径诊断。
