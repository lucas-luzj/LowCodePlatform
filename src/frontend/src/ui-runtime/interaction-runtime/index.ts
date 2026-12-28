/**
 * C3 Interaction Runtime 入口：
 * - InteractionDefinition 解析与受限条件/上下文映射
 * - Operation API Adapter（仅调用正式 Operation API，不提供 A2 CRUD 写入路径）
 * - 受控动作：Navigation / Selection / Input / Presentation / Composition
 * - 结果反馈：Succeeded / Rejected / Failed / OutcomeUnknown / InProgress
 * - Vue composable 与 InteractionHost 组件
 */
export * from './types';
export * from './context';
export * from './condition';
export * from './parse';
export * from './operation-adapter';
export * from './runtime';
export * from './use-interaction';
export { default as InteractionHost } from './InteractionHost.vue';
