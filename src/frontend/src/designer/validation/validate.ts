import type {
  ComponentManifest,
  Diagnostic,
  DiagnosticSeverity,
  LayoutNode,
  UiDefinition,
} from '../../shared/contracts';
import {
  FORBIDDEN_FIELD_NAMES,
  SUPPORTED_RUNTIME_ABI,
  validateUiDefinition,
} from '../../shared/contracts';
import { resolveComponent, validateProps } from '../../ui-runtime/component-registry';
import { PAGE_NODE_ID, collectNodeIds, isRecord } from '../workbench/document-utils';
import type {
  DesignerDiagnostic,
  DesignerReferenceResolver,
  DesignerValidationOptions,
  DesignerValidationReport,
} from './types';
import { buildPathIndex, finalizeDiagnostics, suggestFix } from './diagnostics-utils';
import { collectDesignQualityDiagnostics } from './quality';

const MAX_DEPTH_DEFAULT = 32;
const LAYOUT_TYPES = new Set(['stack', 'grid', 'flex', 'component']);
const SOURCE_CODE_PATTERN =
  /(export\s+default|<template[\s>]|<\/template>|<script[\s>]|new\s+Function\s*\(|\beval\s*\(|=>\s*\{|\bfunction\s*\([^)]*\)\s*\{)/i;
const SQL_PATTERN =
  /\b(select\s+[\s\S]+\s+from|insert\s+into|update\s+\w+\s+set|delete\s+from|drop\s+table|alter\s+table|create\s+table)\b/i;
const SQL_KEY_HINTS = ['sql', 'query_sql', 'raw_sql', 'query_text', 'statement'];

interface ValidationContext {
  document: UiDefinition;
  options: DesignerValidationOptions;
  diagnostics: Diagnostic[];
  seenIds: Set<string>;
  nodeIds: Set<string>;
  viewIds: Set<string>;
  resolver: DesignerReferenceResolver;
}

function push(
  ctx: ValidationContext,
  severity: DiagnosticSeverity,
  code: string,
  message: string,
  path: string,
  source = 'designer-validation',
): void {
  ctx.diagnostics.push({ severity, code, message, path, source });
}

function hasObjectCycle(value: unknown): boolean {
  const ancestors = new WeakSet<object>();
  const visited = new WeakSet<object>();
  const walk = (current: unknown): boolean => {
    if (typeof current !== 'object' || current === null) {
      return false;
    }
    if (ancestors.has(current)) {
      return true;
    }
    if (visited.has(current)) {
      return false;
    }
    visited.add(current);
    ancestors.add(current);
    const children = Array.isArray(current) ? current : Object.values(current as Record<string, unknown>);
    for (const child of children) {
      if (walk(child)) {
        return true;
      }
    }
    ancestors.delete(current);
    return false;
  };
  return walk(value);
}

function scanSourceStrings(
  ctx: ValidationContext,
  value: unknown,
  path: string,
): void {
  if (typeof value === 'string') {
    if (SOURCE_CODE_PATTERN.test(value)) {
      push(ctx, 'error', 'FORBIDDEN_SOURCE_CODE', '设计器禁止保存可执行源码/脚本字符串', path);
    }
    return;
  }
  if (Array.isArray(value)) {
    for (const [index, item] of value.entries()) {
      scanSourceStrings(ctx, item, `${path}/${index}`);
    }
    return;
  }
  if (isRecord(value)) {
    for (const [key, child] of Object.entries(value)) {
      scanSourceStrings(ctx, child, `${path}/${key}`);
    }
  }
}

function scanBindingContent(ctx: ValidationContext, value: unknown, path: string): void {
  if (typeof value === 'string') {
    if (SQL_PATTERN.test(value)) {
      push(ctx, 'error', 'SQL_IN_BINDING', '绑定/动作中禁止包含 SQL 语句字符串', path);
    }
    if (SOURCE_CODE_PATTERN.test(value)) {
      push(ctx, 'error', 'FORBIDDEN_SOURCE_CODE', '绑定/动作中禁止包含可执行源码字符串', path);
    }
    return;
  }
  if (Array.isArray(value)) {
    for (const [index, item] of value.entries()) {
      scanBindingContent(ctx, item, `${path}/${index}`);
    }
    return;
  }
  if (isRecord(value)) {
    for (const [key, child] of Object.entries(value)) {
      const childPath = `${path}/${key}`;
      const lower = key.toLowerCase();
      if (FORBIDDEN_FIELD_NAMES.has(lower)) {
        const code = SQL_KEY_HINTS.includes(lower) ? 'SQL_IN_BINDING' : 'FORBIDDEN_FIELD';
        push(ctx, 'error', code, `绑定/动作中禁止字段 ${key}`, childPath);
      }
      scanBindingContent(ctx, child, childPath);
    }
  }
}

function checkConditionRef(
  ctx: ValidationContext,
  raw: unknown,
  path: string,
  label: string,
): void {
  if (!isRecord(raw)) {
    return;
  }
  const expressionId = raw['expression_id'];
  if (typeof expressionId !== 'string') {
    return;
  }
  const version = typeof raw['expression_version'] === 'number' ? raw['expression_version'] : undefined;
  const resolve = ctx.resolver.resolveExpression;
  const result = resolve ? resolve(expressionId, version) : undefined;
  if (result === false) {
    push(ctx, 'error', 'UNRESOLVED_EXPRESSION', `${label}引用的表达式 ${expressionId} 不可解析`, `${path}/expression_id`);
  } else if (result === undefined) {
    push(
      ctx,
      'warning',
      'UNVERIFIED_EXPRESSION',
      `未提供表达式解析器，无法验证 ${label}表达式 ${expressionId}`,
      `${path}/expression_id`,
    );
  }
}

function validateDataBinding(
  ctx: ValidationContext,
  raw: unknown,
  path: string,
): void {
  if (!isRecord(raw)) {
    return;
  }
  scanBindingContent(ctx, raw, path);
  const source = raw['source'];
  if (!isRecord(source)) {
    return;
  }
  const type = source['type'];
  if (type === 'bqm_query') {
    const queryId = source['query_id'];
    const queryVersion = source['query_version'];
    if (typeof queryId !== 'string' || queryId.length === 0) {
      push(ctx, 'error', 'BINDING_MISSING_QUERY', 'bqm_query 数据绑定缺少 query_id', `${path}/source/query_id`);
      return;
    }
    if (typeof queryVersion !== 'number' || !Number.isInteger(queryVersion) || queryVersion < 1) {
      push(
        ctx,
        'error',
        'BINDING_MISSING_QUERY',
        'bqm_query 数据绑定缺少合法的 query_version',
        `${path}/source/query_version`,
      );
      return;
    }
    const resolve = ctx.resolver.resolveQuery;
    const result = resolve ? resolve(queryId, queryVersion) : undefined;
    if (result === false) {
      push(
        ctx,
        'error',
        'UNRESOLVED_QUERY',
        `数据绑定引用的查询 ${queryId}@${queryVersion} 不可解析`,
        `${path}/source/query_id`,
      );
    } else if (result === undefined) {
      push(
        ctx,
        'warning',
        'UNVERIFIED_QUERY',
        `未提供查询解析器，无法验证查询 ${queryId}@${queryVersion}`,
        `${path}/source/query_id`,
      );
    }
    return;
  }
  if (type === 'readonly_resource') {
    const resourceId = source['resource_id'];
    if (typeof resourceId !== 'string' || resourceId.length === 0) {
      push(
        ctx,
        'error',
        'BINDING_MISSING_RESOURCE',
        'readonly_resource 数据绑定缺少 resource_id',
        `${path}/source/resource_id`,
      );
      return;
    }
    const version = typeof source['resource_version'] === 'number' ? source['resource_version'] : undefined;
    const resolve = ctx.resolver.resolveResource;
    const result = resolve ? resolve(resourceId, version) : undefined;
    if (result === false) {
      push(
        ctx,
        'error',
        'UNRESOLVED_RESOURCE',
        `数据绑定引用的只读资源 ${resourceId} 不可解析`,
        `${path}/source/resource_id`,
      );
    } else if (result === undefined) {
      push(
        ctx,
        'warning',
        'UNVERIFIED_RESOURCE',
        `未提供资源解析器，无法验证只读资源 ${resourceId}`,
        `${path}/source/resource_id`,
      );
    }
  }
}

function validateAction(ctx: ValidationContext, raw: unknown, path: string): void {
  if (!isRecord(raw)) {
    return;
  }
  const type = raw['type'];
  if (type === 'command') {
    const command = raw['command'];
    if (!isRecord(command)) {
      return;
    }
    scanBindingContent(ctx, command, `${path}/command`);
    const operationId = command['operation_id'];
    const operationVersion = command['operation_version'];
    const hasId = typeof operationId === 'string' && operationId.length > 0;
    const hasVersion =
      typeof operationVersion === 'number' && Number.isInteger(operationVersion) && operationVersion >= 1;
    if (!hasId) {
      push(
        ctx,
        'error',
        'COMMAND_MISSING_OPERATION_ID',
        '命令绑定缺少 operation_id',
        `${path}/command/operation_id`,
      );
    }
    if (!hasVersion) {
      push(
        ctx,
        'error',
        'COMMAND_MISSING_VERSION',
        '命令绑定缺少合法的 operation_version',
        `${path}/command/operation_version`,
      );
    }
    if (hasId && hasVersion) {
      const resolve = ctx.resolver.resolveOperation;
      const result = resolve ? resolve(operationId, operationVersion) : undefined;
      if (result === false) {
        push(
          ctx,
          'error',
          'UNRESOLVED_OPERATION',
          `命令绑定引用的 Operation ${operationId}@${operationVersion} 不可解析`,
          `${path}/command/operation_id`,
        );
      } else if (result === undefined) {
        push(
          ctx,
          'warning',
          'UNVERIFIED_OPERATION',
          `未提供 Operation 解析器，无法验证 ${operationId}@${operationVersion}`,
          `${path}/command/operation_id`,
        );
      }
    }
    const target = command['target'];
    if (isRecord(target) && typeof target['entity_id'] === 'string' && target['entity_id'].length > 0) {
      const entityId = target['entity_id'];
      const resolveEntity = ctx.resolver.resolveEntity;
      const entityResult = resolveEntity ? resolveEntity(entityId) : undefined;
      if (entityResult === false) {
        push(
          ctx,
          'error',
          'UNRESOLVED_ENTITY',
          `命令绑定引用的实体 ${entityId} 不可解析`,
          `${path}/command/target/entity_id`,
        );
      } else if (entityResult === undefined) {
        push(
          ctx,
          'warning',
          'UNVERIFIED_ENTITY',
          `未提供实体解析器，无法验证实体 ${entityId}`,
          `${path}/command/target/entity_id`,
        );
      }
    }
    return;
  }
  if (type === 'navigation') {
    const target = raw['target'];
    if (!isRecord(target)) {
      return;
    }
    if (typeof target['page_id'] === 'string' && target['page_id'].length > 0) {
      const pageId = target['page_id'];
      const resolvePage = ctx.resolver.resolvePage;
      const pageResult = resolvePage ? resolvePage(pageId) : undefined;
      if (pageResult === false) {
        push(
          ctx,
          'error',
          'UNRESOLVED_PAGE',
          `导航目标页面 ${pageId} 不可解析`,
          `${path}/target/page_id`,
        );
      } else if (pageResult === undefined) {
        push(
          ctx,
          'warning',
          'UNVERIFIED_PAGE',
          `未提供页面解析器，无法验证页面 ${pageId}`,
          `${path}/target/page_id`,
        );
      }
    }
    if (typeof target['view_id'] === 'string' && target['view_id'].length > 0) {
      if (!ctx.viewIds.has(target['view_id'])) {
        push(
          ctx,
          'error',
          'UNRESOLVED_VIEW',
          `导航目标视图 ${target['view_id']} 不存在于当前页面`,
          `${path}/target/view_id`,
        );
      }
    }
    scanBindingContent(ctx, target, `${path}/target`);
    return;
  }
  if (type === 'composition') {
    const steps = raw['steps'];
    if (Array.isArray(steps)) {
      for (const [index, step] of steps.entries()) {
        validateAction(ctx, step, `${path}/steps/${index}`);
      }
    }
  }
}

function validateComponentNode(
  ctx: ValidationContext,
  node: Record<string, unknown>,
  path: string,
): void {
  const component = node['component'];
  if (!isRecord(component)) {
    return;
  }
  const componentId = component['component_id'];
  const version = component['version'];
  if (typeof componentId !== 'string' || typeof version !== 'string') {
    return;
  }
  const props = isRecord(component['props']) ? component['props'] : {};
  scanSourceStrings(ctx, props, `${path}/component/props`);
  let manifest: ComponentManifest | undefined;
  let abiVersion: string | undefined;
  let handled = false;
  const customResolver = ctx.resolver.resolveComponent;
  if (customResolver) {
    const resolved = customResolver(componentId, version);
    if (resolved === false) {
      push(
        ctx,
        'error',
        'UNRESOLVED_COMPONENT',
        `组件 ${componentId}@${version} 不可解析`,
        `${path}/component/component_id`,
      );
      handled = true;
    } else if (resolved === true) {
      handled = true;
    } else if (resolved && typeof resolved === 'object') {
      handled = true;
      if (resolved.manifest) {
        manifest = resolved.manifest;
      }
      if (typeof resolved.abi_version === 'string') {
        abiVersion = resolved.abi_version;
      } else if (manifest && typeof manifest.supported_runtime_abi === 'string') {
        abiVersion = manifest.supported_runtime_abi;
      }
      if (!manifest && !abiVersion) {
        handled = false;
      }
    }
  }
  if (!handled) {
    const resolution = resolveComponent(componentId, version, SUPPORTED_RUNTIME_ABI);
    if (resolution.ok) {
      manifest = resolution.entry.manifest;
      abiVersion = manifest.supported_runtime_abi;
    } else {
      for (const diagnostic of resolution.diagnostics) {
        const suffix = diagnostic.code === 'UNSUPPORTED_ABI' ? '/component/version' : '/component/component_id';
        push(
          ctx,
          diagnostic.severity,
          diagnostic.code,
          diagnostic.message,
          `${path}${suffix}`,
          diagnostic.source ?? 'component-registry',
        );
      }
    }
  }
  if (abiVersion !== undefined && abiVersion !== SUPPORTED_RUNTIME_ABI) {
    push(
      ctx,
      'error',
      'UNSUPPORTED_ABI',
      `组件 ${componentId}@${version} 的 ABI 版本 ${abiVersion} 与运行时 ABI ${SUPPORTED_RUNTIME_ABI} 不兼容`,
      `${path}/component/version`,
    );
  }
  if (manifest) {
    const validation = validateProps(props, manifest.props_schema, `${path}/component/props`);
    for (const diagnostic of validation.diagnostics) {
      push(
        ctx,
        diagnostic.severity,
        diagnostic.code,
        diagnostic.message,
        diagnostic.path ?? `${path}/component/props`,
        diagnostic.source ?? 'component-props',
      );
    }
  }
}

function traverseLayout(
  ctx: ValidationContext,
  raw: unknown,
  path: string,
  depth: number,
): void {
  const maxDepth = ctx.options.maxDepth ?? MAX_DEPTH_DEFAULT;
  if (depth > maxDepth) {
    push(ctx, 'error', 'LAYOUT_DEPTH_EXCEEDED', `布局树嵌套超过 ${maxDepth} 层`, path);
    return;
  }
  if (!isRecord(raw)) {
    return;
  }
  const type = raw['type'];
  if (typeof type !== 'string' || !LAYOUT_TYPES.has(type)) {
    return;
  }
  const id = raw['id'];
  if (typeof id === 'string' && id.length > 0) {
    if (ctx.seenIds.has(id)) {
      push(ctx, 'error', 'DUPLICATE_NODE_ID', `布局节点 id 重复：${id}`, `${path}/id`);
    } else {
      ctx.seenIds.add(id);
    }
  }
  if (isRecord(raw['visible_when'])) {
    checkConditionRef(ctx, raw['visible_when'], `${path}/visible_when`, '节点显示条件');
  }
  if (type === 'component') {
    validateComponentNode(ctx, raw, path);
    const component = raw['component'];
    if (isRecord(component) && Array.isArray(component['children'])) {
      for (const [index, child] of component['children'].entries()) {
        traverseLayout(ctx, child, `${path}/component/children/${index}`, depth + 1);
      }
    }
    return;
  }
  if (Array.isArray(raw['children'])) {
    for (const [index, child] of raw['children'].entries()) {
      traverseLayout(ctx, child, `${path}/children/${index}`, depth + 1);
    }
  }
}

function validateInteraction(
  ctx: ValidationContext,
  raw: unknown,
  path: string,
): void {
  if (!isRecord(raw)) {
    return;
  }
  scanBindingContent(ctx, raw, path);
  const trigger = raw['trigger'];
  if (isRecord(trigger) && typeof trigger['source_node_id'] === 'string' && trigger['source_node_id'].length > 0) {
    if (!ctx.nodeIds.has(trigger['source_node_id'])) {
      push(
        ctx,
        'error',
        'UNRESOLVED_SOURCE_NODE',
        `交互触发器引用的节点 ${trigger['source_node_id']} 不存在`,
        `${path}/trigger/source_node_id`,
      );
    }
  }
  if (isRecord(raw['condition'])) {
    checkConditionRef(ctx, raw['condition'], `${path}/condition`, '交互条件');
  }
  if (isRecord(raw['action'])) {
    validateAction(ctx, raw['action'], `${path}/action`);
  }
  const resultHandling = raw['result_handling'];
  if (isRecord(resultHandling)) {
    for (const branchKey of ['success', 'rejected', 'failed', 'outcome_unknown']) {
      const branch = resultHandling[branchKey];
      if (isRecord(branch) && isRecord(branch['navigation'])) {
        validateAction(ctx, branch['navigation'], `${path}/result_handling/${branchKey}/navigation`);
      }
    }
  }
  if (isRecord(raw['navigation'])) {
    validateAction(ctx, raw['navigation'], `${path}/navigation`);
  }
}

/**
 * 实时校验设计器文档：结构 Schema、组件解析/ABI/props_schema、布局合法性、
 * 绑定/引用可解析性、禁止字段与源码/SQL 内容，并附带设计质量检查（仅 warning/info）。
 * 错误可定位到节点与属性路径。
 */
export function validateDesignerDocument(
  document: UiDefinition | unknown,
  options: DesignerValidationOptions = {},
): DesignerValidationReport {
  const source = options.source ?? 'designer-validation';
  if (!isRecord(document)) {
    const diagnostics: DesignerDiagnostic[] = [
      {
        severity: 'error',
        level: 'error',
        code: 'INVALID_DOCUMENT',
        message: 'UI Definition 必须为对象',
        path: '',
        source,
        nodeId: PAGE_NODE_ID,
        propertyPath: '/',
      },
    ];
    return { valid: false, diagnostics, errorCount: 1, warningCount: 0, infoCount: 0 };
  }
  const doc = document as unknown as UiDefinition;
  if (hasObjectCycle(doc)) {
    const diagnostics: DesignerDiagnostic[] = [
      {
        severity: 'error',
        level: 'error',
        code: 'LAYOUT_CYCLE_DETECTED',
        message: 'UI Definition 存在循环引用',
        path: '',
        source,
        nodeId: PAGE_NODE_ID,
        propertyPath: '/',
        fix: suggestFix({
          severity: 'error',
          code: 'LAYOUT_CYCLE_DETECTED',
          message: 'UI Definition 存在循环引用',
          path: '',
        }),
      },
    ];
    return { valid: false, diagnostics, errorCount: 1, warningCount: 0, infoCount: 0 };
  }
  const entries = buildPathIndex(doc);
  const rawDiagnostics: Diagnostic[] = [];

  const ctx: ValidationContext = {
    document: doc,
    options,
    diagnostics: rawDiagnostics,
    seenIds: new Set<string>(),
    nodeIds: collectNodeIds(doc),
    viewIds: new Set(
      (Array.isArray(doc.views) ? doc.views : [])
        .map((view) => (isRecord(view) && typeof view['view_id'] === 'string' ? view['view_id'] : undefined))
        .filter((value): value is string => typeof value === 'string'),
    ),
    resolver: options.resolver ?? {},
  };

  try {
    const schemaResult = validateUiDefinition(doc);
    for (const diagnostic of schemaResult.diagnostics) {
      rawDiagnostics.push(diagnostic);
    }
  } catch (error) {
    rawDiagnostics.push({
      severity: 'error',
      code: 'INVALID_DOCUMENT',
      message: `UI Definition 校验异常：${error instanceof Error ? error.message : String(error)}`,
      path: '',
      source,
    });
  }

  const views = Array.isArray(doc.views) ? doc.views : [];
  for (const [viewIndex, view] of views.entries()) {
    if (!isRecord(view)) {
      continue;
    }
    if (view['data_source'] !== undefined) {
      validateDataBinding(ctx, view['data_source'], `/views/${viewIndex}/data_source`);
    }
    if (view['layout']) {
      traverseLayout(ctx, view['layout'], `/views/${viewIndex}/layout`, 0);
    }
  }
  if (doc.layout && isRecord(doc.layout)) {
    traverseLayout(ctx, doc.layout, '/layout', 0);
  }
  if (Array.isArray(doc.interactions)) {
    for (const [index, interaction] of doc.interactions.entries()) {
      validateInteraction(ctx, interaction, `/interactions/${index}`);
    }
  }
  const presentation = doc.presentation;
  if (isRecord(presentation) && Array.isArray(presentation['display_rules'])) {
    for (const [index, rule] of presentation['display_rules'].entries()) {
      if (isRecord(rule) && isRecord(rule['condition'])) {
        checkConditionRef(ctx, rule['condition'], `/presentation/display_rules/${index}/condition`, '显示规则');
      }
    }
  }

  if (options.designQuality !== false) {
    try {
      const qualityDiagnostics = collectDesignQualityDiagnostics(doc, options);
      for (const diagnostic of qualityDiagnostics) {
        rawDiagnostics.push(diagnostic);
      }
    } catch {
      // 质量检查为辅助诊断，异常不影响基础校验结果。
    }
  }

  const diagnostics = finalizeDiagnostics(rawDiagnostics, entries, source);
  const errorCount = diagnostics.filter((d) => d.level === 'error').length;
  const warningCount = diagnostics.filter((d) => d.level === 'warning').length;
  const infoCount = diagnostics.filter((d) => d.level === 'info').length;
  return {
    valid: errorCount === 0,
    diagnostics,
    errorCount,
    warningCount,
    infoCount,
  };
}

export function layoutNodeIds(document: UiDefinition): Set<string> {
  return collectNodeIds(document);
}

export function layoutNodeType(node: LayoutNode): LayoutNode['type'] {
  return node.type;
}
