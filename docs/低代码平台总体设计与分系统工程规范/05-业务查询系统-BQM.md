# 05｜业务查询系统（BQM）

## 职责
统一 Query IR，供列表、关联选择、报表、看板、API 和 AI 查询使用。BQM 不是 SQL 生成器，外部 SQL 字符串不属于合法 Query Definition。

## 查询类型
Q1 Entity、Q2 Relationship、Q3 Aggregate、Q4 Analytical、Q5 Derived、Q6 Temporal。第一阶段优先 Q1-Q3。

## Query Definition
包含 Source、Projection、Relationships、Filter、Grouping、Aggregation、Having、Sorting、Pagination、Parameters、Computations、Security Context、Execution Policy。Entity/Field/Relationship 引用 BDM 稳定 ID；表达式使用受限 AST。

## Grain 与关联放大
每个查询声明结果粒度 Grain。多个一对多 JOIN 可能放大金额/计数。编译器识别基数风险，使用 EXISTS、预聚合或受控子查询。禁止将错误聚合结果返回业务用户。

## Filter/分页
Filter AST 明确 AND/OR/NOT、比较、集合、范围、Null/Unknown。排序字段白名单化。大数据优先 Cursor/Keyset；Offset 仅用于可控场景。

## 权限
先验证主体和部门上下文，再验证 Entity/Query/Field 权限，获取 RecordScope 并注入计划，最后执行过滤、聚合、排序和分页。不能先查全量再应用层删数据。敏感维度支持分组限制和小样本隐藏。

## 指标
MetricDefinition 明确口径、粒度、状态范围、退货/冲销、币种、单位、新鲜度和版本。不同币种金额不得直接汇总。

## 性能安全
查询成本预算；同步/异步/拒绝策略；参数化 SQL；编译器唯一生成 SQL；JSONB 投影索引；缓存键含权限上下文和定义版本；超时、行数、扫描量、并发限制。

## 验收
多一对多不放大金额；部门权限在聚合前生效；多币种不混算；稳定分页；未授权字段不可投影；高成本查询异步化或拒绝；废弃字段编译期诊断。
