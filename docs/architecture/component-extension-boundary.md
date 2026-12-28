# 组件扩展体系边界（Component Extension Boundary）

- **状态**：v1 冻结（BC-FIX-006）
- **适用范围**：`src/frontend/src/ui-runtime/component-registry/**` 与 UI Definition / Render Plan 渲染链路
- **关联契约**：`component-manifest/1.0.0`、`component-abi/1.0`

## 1. 三层职责

| 层 | 职责 | 载体 / 位置 | 不负责 |
|---|---|---|---|
| **Component Contract** | 声明组件身份、版本、完整性字段、权限、能力、网络访问、数据绑定、ABI 兼容与受限 `props_schema`；只允许数据，不允许任何可执行源码字段 | `definitions/schemas/ui/component-manifest.schema.json`、`src/frontend/src/shared/contracts/**` | 组件实现、注册流程、运行时状态 |
| **Component Package** | 把「来源 + Manifest + 组件实现对象」封装为受控包描述，并声明来源分类（`builtin` / `verified_package`）与校验器接口 | `ComponentPackageDescriptor`、`ComponentPackageVerifier`（`component-registry/registry.ts`） | 渲染组件、解析页面数据绑定 |
| **Component Runtime** | 校验包来源与完整性、执行白名单/verifier 校验、维护进程内注册表、按 ABI 与完整性状态 fail-closed 解析组件 | `component-registry/registry.ts`、`component-registry/builtins.ts`、`component-registry/builtin-allowlist.ts` | 从网络下载代码、动态编译/执行组件源码 |

## 2. v1 扩展策略（仅内置白名单）

1. **仅允许内置组件白名单**：`source: 'builtin'` 的组件包必须同时满足：
   - `component_id` 属于 `builtins.ts` / `builtin-allowlist.ts` 导出的内置 `component_id` 集合；
   - `author.organization === 'form9'`；
   - `package_hash` 与内置清单中同 `component_id + version` 的期望值一致；
   - 否则拒绝 `COMPONENT_PACKAGE_UNVERIFIED`。
2. **受审核组件包为后续阶段能力**：`source: 'verified_package'` 必须由调用方提供 `ComponentPackageVerifier`；缺省/无 verifier → `COMPONENT_PACKAGE_UNVERIFIED`，verifier 返回 `false` 或抛错 → `COMPONENT_PACKAGE_SIGNATURE_INVALID`。v1 仓库内不内置任何真实签名密钥或远程分发通道。
3. **禁止 `external` 与未知来源**：`source: 'external'` 或任何未识别来源一律 `EXTERNAL_COMPONENT_NOT_ALLOWED`，绝不动态执行远程/未审核组件代码。
4. **禁止服务端上传任意 Vue/JS 并在浏览器执行**：UI Runtime 不提供上传组件源码、`eval` / `new Function` / 动态 `import()` / `v-html` 等可执行注入入口（由 `c1-security.test.ts` 等安全测试持续扫描）。
5. **UI Definition / Render Plan 仅作数据**：页面定义只声明组件引用、属性值与数据绑定，不包含可执行源码；渲染时只能解析已注册且校验通过的组件。
6. **`registerComponent` 兼容入口**：保留旧签名，但内部等价于 `registerComponentPackage({ source: 'builtin', ... })`，非内置 `component_id` 一律拒绝。
7. **`resolveComponent` fail-closed**：未知组件、ABI 不匹配、来源非法、完整性标记不一致或内置白名单复核失败均拒绝渲染，不降级执行。

### 完整性语义声明

- `manifest-helpers.ts` 的 `deterministicPackageHash` 是**非密码学**的内置组件确定性摘要（仅生成 `sha256:` 形状字符串，满足 Manifest 完整性字段格式），保留导出名仅为兼容既有测试与快照，**不是安全机制**。
- `createBuiltinManifest` 固定 `signature.key_id: 'form9-builtin'`；`signature` 字段仅满足 Manifest Schema 结构要求，**不对内置组件做密码学签名验证**。
- 内置组件完整性由**白名单**（`component_id` + `author.organization === 'form9'` + 期望 `package_hash`）保证；`verified_package` 的完整性由外部注入的 verifier 保证。

## 3. 诊断码清单

| 诊断码 | 触发条件 | 是否注册/渲染 |
|---|---|---|
| `EXTERNAL_COMPONENT_NOT_ALLOWED` | `source: 'external'` 或未知来源；解析时发现条目来源非法 | 拒绝 |
| `COMPONENT_PACKAGE_UNVERIFIED` | `builtin` 未通过内置白名单；`verified_package` 缺省/无 verifier；解析时完整性标记或内置白名单复核不一致 | 拒绝 |
| `COMPONENT_PACKAGE_SIGNATURE_INVALID` | `verified_package` 的 verifier 返回 `false` 或抛错 | 拒绝 |
| `INVALID_COMPONENT_PACKAGE` | 组件包描述不是对象 | 拒绝 |
| `INVALID_COMPONENT_MANIFEST` | Manifest 不是对象 | 拒绝 |
| `NETWORK_ACCESS_FORBIDDEN` | `network_access.allowed === true` | 拒绝 |
| `NETWORK_ACCESS_VIOLATION` | `network_access.allowed === false` 仍声明 endpoints | 拒绝 |
| `UNSUPPORTED_RUNTIME_ABI` / `UNSUPPORTED_ABI` | 组件声明 ABI 或请求 ABI 与运行时 `1.0` 不精确匹配 | 拒绝 |
| `INVALID_COMPONENT_IMPLEMENTATION` | 组件实现不是 Vue 组件对象/函数 | 拒绝 |
| `DUPLICATE_COMPONENT` | 同 `component_id@version` 重复注册 | 拒绝 |
| `UNKNOWN_COMPONENT` | 解析未注册的 `component_id@version` | 拒绝 |
| `MISSING_FIELD` / `INVALID_FORMAT` / `INVALID_ENUM` / `FORBIDDEN_FIELD` 等 Manifest 校验码 | 由 `validateComponentManifest` 产生 | 拒绝 |

## 4. 后续阶段边界

- 受审核组件包的签名校验、密钥管理与分发渠道不在 v1 范围；接入时须新增独立的 verifier 实现与密钥治理方案，不得复用 `deterministicPackageHash` 或固定演示 `signature` 作为安全依据。
- 任何扩展方案都必须继续保证：UI Definition 仅数据、组件实现不来自服务端上传、运行时无远程/动态代码加载入口。
