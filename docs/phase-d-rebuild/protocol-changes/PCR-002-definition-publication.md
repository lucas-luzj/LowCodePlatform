# PCR-002：分阶段定义供给与只读版本绑定

**提案，未批准。** 所有者：Definition、BDM、BQM、Operation/Workflow 和主控；影响 D1–D3、D5、D6。阻塞：`BLOCKED: CONTRACT_UNDEFINED`。

- **现状和缺口**：`IDefinitionRepository.ImportPackageAtomicAsync` 批量导入 v1 草稿；更新生命周期、映射编译和 D 发布不存在正式共同事务。`RecordIdentityResolver` 默认按当前定义解析，`StorageMappingResolver.ResolveOrCompileAsync` 可能写入；定义逐版本读取无法保证全链路只读。
- **业务场景**：订单模块发布 v1、v2，并行读两个版本；准备 v3 失败或发布 worker 崩溃，仍只看见完整 v2。当客户端超时查同一发布标识，不能写成两个版本。
- **建议变更**：提供按发布标识幂等准备、可见性隔离、明确版本收据、纯读定义与映射解析、原子激活及状态查询的批准端口。稳定绑定 BQM/Operation/Workflow/C 引用；重试只能补同一发布、不能回退当前定义。保持 D 的 job 和指针由 D 所有，上游事务通过同一受审边界参与，不暴露私表。
- **替代与兼容**：不改 A1 包导入语义；以新增并版本化的能力迁移，旧 `latest` 读取不能冒充固定版本。拒绝“读取时供给”、单资源顺序发布后反向回滚。新版本支持待准备工件且默认不可见；旧路由更改由上游审批。
- **向量**：同发布并发重复/内容冲突、v1/v2 交错读取、当前/历史版本行数与映射不变、无现成版本时无写入、过期 worker/提交未知/中断恢复、未授权读取不可见、旧客户端不受影响。
