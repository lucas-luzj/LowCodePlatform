# Change Manifest Template

- **task_id**: `<A0X>`
- **base_contract_revision**: `definition-contract/1.0.0`
- **status**: `completed | blocked`

## 1. 变更原因
（一句话说明本任务完成了什么）

## 2. 实际修改文件清单
- `path/to/file.cs`（新增/修改）

## 3. 越界与契约影响检查
- 是否修改 `definitions/schemas/**`：`否`
- 是否修改 `database/migrations/001_definition_schema.sql`：`否`
- 是否修改 `Definition.Contracts/**`：`否`
- 是否新增 NuGet 依赖：`否`（若是，写明原因）

## 4. 验证命令与真实输出
```text
命令：
结果摘要：通过 X，失败 0，跳过 0，警告 0，错误 0
```

## 5. 已知风险 / 未决问题 / 给后续任务的接口说明
（无则填"无"）
