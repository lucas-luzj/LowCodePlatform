# PCR-002 迁移计划

## 1. 旧写入口收敛

- 新增配置 `Runtime:LegacyRecordWrites:Enabled`，缺省 `false`（`src/backend/Platform.Api/appsettings.json` 显式声明）。
- 缺省情况下以下写入端点返回 403 `LEGACY_WRITE_DISABLED`，消息指向 `POST /api/v1/runtime/operations/{operationId}/execute`：
  - `RuntimeRecordEndpoints`：POST / PATCH / DELETE
  - `RuntimeRelationEndpoints`：POST / DELETE
- `GET` 读接口不变；底层 `IBusinessDataRuntime` 写方法保留，仅作为 Operation 内部/迁移窗口实现细节，默认不可被业务端点调用。
- 迁移窗口：运维/测试可显式设置 `Runtime:LegacyRecordWrites:Enabled=true` 临时恢复旧行为；不得作为长期路径。

## 2. Operation 定义迁移

- 既有 Operation 定义无需修改：未声明 `operation_kind` 时按 `update` 处理，行为与既有测试保持一致。
- 新业务写入使用 `operation_kind=create/delete` 的定义，经管理端点注册并发布后由统一执行端点调用。
- 主从写入：主实体 create 定义声明 `child_collections`；子记录绑定既有父记录使用 `parent_binding`。

## 3. 测试夹具调整（显式迁移窗口，非删除/弱化测试）

以下测试夹具显式设置 `Runtime:LegacyRecordWrites:Enabled=true` 以保留旧接口播种/回归，并在代码中注释为迁移窗口：

- `tests/Operation.IntegrationTests/Support/OperationApiTestBase.cs`（`OperationApiFactory` 默认 true；新增 `legacyRecordWritesEnabled` 参数，默认拒绝测试传 `null` 验证缺省关闭）
- `tests/BusinessData.IntegrationTests/Api/RuntimeApiTestSupport.cs`
- `tests/Query.IntegrationTests/Api/QueryApiTestSupport.cs`
- `tests/Workflow.IntegrationTests/Support/WorkflowApiFactory.cs`

新增默认拒绝测试：`OperationWriteModelTests.LegacyCrudWriteEndpoints_DisabledByDefault_AndReadEndpointsStillWork`。

## 4. 数据库迁移

无新增迁移；复用现有 `business.business_record` 与 `operation.*` 表结构。未修改 `001`–`010` 迁移历史。

## 5. 回滚策略

- 代码回滚即可恢复旧入口行为；配置开关可即时放开旧入口（迁移窗口）。
- 已创建的 create/delete Operation 定义与业务记录保持数据兼容。
