import type { Diagnostic, DiagnosticSeverity, UiDefinition } from '../../shared/contracts';
import { PAGE_NODE_ID, isRecord, viewNodeId } from '../workbench/document-utils';
import type { DesignerDiagnostic, DiagnosticFix } from './types';

export interface PathIndexEntry {
  path: string;
  nodeId: string;
}

export function buildPathIndex(document: UiDefinition): PathIndexEntry[] {
  const entries: PathIndexEntry[] = [{ path: '', nodeId: PAGE_NODE_ID }];
  const walk = (node: unknown, path: string): void => {
    if (!isRecord(node)) {
      return;
    }
    const id = node['id'];
    if (typeof id === 'string' && id.length > 0) {
      entries.push({ path, nodeId: id });
    }
    const type = node['type'];
    if (type === 'component') {
      const component = node['component'];
      if (isRecord(component) && Array.isArray(component['children'])) {
        for (const [index, child] of component['children'].entries()) {
          walk(child, `${path}/component/children/${index}`);
        }
      }
      return;
    }
    if (Array.isArray(node['children'])) {
      for (const [index, child] of node['children'].entries()) {
        walk(child, `${path}/children/${index}`);
      }
    }
  };
  const views = Array.isArray(document.views) ? document.views : [];
  for (const [viewIndex, view] of views.entries()) {
    if (!isRecord(view)) {
      continue;
    }
    if (typeof view['view_id'] === 'string') {
      entries.push({ path: `/views/${viewIndex}`, nodeId: viewNodeId(view['view_id']) });
    }
    if (view['layout']) {
      walk(view['layout'], `/views/${viewIndex}/layout`);
    }
  }
  if (document.layout) {
    walk(document.layout, '/layout');
  }
  entries.sort((a, b) => b.path.length - a.path.length);
  return entries;
}

export function locatePath(entries: PathIndexEntry[], path: string): { nodeId: string; propertyPath: string } {
  for (const entry of entries) {
    if (entry.path === '') {
      continue;
    }
    if (path === entry.path || path.startsWith(`${entry.path}/`)) {
      const suffix = path.slice(entry.path.length);
      return { nodeId: entry.nodeId, propertyPath: suffix === '' ? '/' : suffix };
    }
  }
  return { nodeId: PAGE_NODE_ID, propertyPath: path === '' ? '/' : path };
}

export function suggestFix(diagnostic: Diagnostic): DiagnosticFix | undefined {
  switch (diagnostic.code) {
    case 'MISSING_PROP':
      return { label: '补充必填属性', description: '按组件 Manifest 的 props_schema 补充缺失的必填属性' };
    case 'UNKNOWN_COMPONENT':
      return { label: '移除或替换未知组件' };
    case 'UNSUPPORTED_ABI':
    case 'UNSUPPORTED_RUNTIME_ABI':
      return { label: '升级运行时或替换为 ABI 兼容组件' };
    case 'FORBIDDEN_FIELD':
    case 'FORBIDDEN_SOURCE_CODE':
    case 'SQL_IN_BINDING':
    case 'SQL_STRING_FORBIDDEN':
      return { label: '删除禁止字段或源码/SQL 内容' };
    case 'COMMAND_MISSING_VERSION':
      return { label: '补充 operation_version' };
    case 'COMMAND_MISSING_OPERATION_ID':
      return { label: '补充 operation_id' };
    case 'BINDING_MISSING_QUERY':
      return { label: '补充 query_id 与 query_version' };
    case 'DUPLICATE_NODE_ID':
      return { label: '修改重复的节点 id' };
    case 'LAYOUT_DEPTH_EXCEEDED':
      return { label: '降低布局嵌套层级' };
    case 'LAYOUT_CYCLE_DETECTED':
      return { label: '移除循环引用' };
    case 'INVALID_PROP_TYPE':
    case 'UNKNOWN_PROP':
    case 'INVALID_PROP_ENUM':
    case 'INVALID_PROP_VALUE':
    case 'PROP_VALUE_OUT_OF_RANGE':
    case 'PROP_VALUE_TOO_SHORT':
    case 'PROP_VALUE_TOO_LONG':
    case 'INVALID_PROP_FORMAT':
      return { label: '修正属性值以匹配 props_schema' };
    case 'CONTENT_OVERFLOW':
      return { label: '缩短文本或调整布局宽度/列数', description: '避免长文本在固定宽度或窄屏容器中溢出' };
    case 'INVISIBLE_COMPONENT':
      return { label: '补充可见内容或移除隐藏节点' };
    case 'EMPTY_CONTAINER':
      return { label: '向容器添加内容或移除空容器' };
    case 'HORIZONTAL_SCROLL_RISK':
      return { label: '减少网格列数/固定宽度或配置移动端卡片降级' };
    case 'TOUCH_TARGET_TOO_SMALL':
      return { label: '增大交互控件尺寸至最小触控区域（建议 >= 44px）' };
    case 'CONTRAST_INSUFFICIENT':
      return { label: '调整前景/背景颜色以满足 WCAG 对比度' };
    case 'FORM_DENSITY_HIGH':
      return { label: '拆分表单分组或增大间距以降低密度' };
    case 'OPERATION_FEEDBACK_MISSING':
      return { label: '为命令交互补充 feedback 或 result_handling 反馈提示' };
    default:
      if (diagnostic.code.startsWith('UNRESOLVED_')) {
        return { label: '检查并修正引用的定义' };
      }
      return undefined;
  }
}

export function finalizeDiagnostics(
  raw: Diagnostic[],
  entries: PathIndexEntry[],
  source: string,
): DesignerDiagnostic[] {
  const seen = new Set<string>();
  const result: DesignerDiagnostic[] = [];
  for (const diagnostic of raw) {
    const key = `${diagnostic.severity}|${diagnostic.code}|${diagnostic.path ?? ''}`;
    if (seen.has(key)) {
      continue;
    }
    seen.add(key);
    const path = diagnostic.path ?? '';
    const location = locatePath(entries, path);
    const fix = suggestFix(diagnostic);
    result.push({
      ...diagnostic,
      severity: diagnostic.severity as DiagnosticSeverity,
      level: diagnostic.severity,
      source: diagnostic.source ?? source,
      nodeId: location.nodeId,
      propertyPath: location.propertyPath,
      ...(fix ? { fix } : {}),
    });
  }
  return result;
}
