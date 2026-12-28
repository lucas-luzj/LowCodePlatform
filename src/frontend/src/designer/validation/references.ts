import type { LayoutNode, UiDefinition } from '../../shared/contracts';
import { isRecord } from '../workbench/document-utils';
import type { ComponentReferenceRecord } from './types';

function collectFromNode(
  node: unknown,
  path: string,
  componentId: string,
  pageId: string,
  viewId: string | undefined,
  out: ComponentReferenceRecord[],
): void {
  if (!isRecord(node)) {
    return;
  }
  const type = node['type'];
  if (type === 'component') {
    const component = node['component'];
    if (isRecord(component) && component['component_id'] === componentId) {
      const version = typeof component['version'] === 'string' ? component['version'] : '';
      const nodeId = typeof node['id'] === 'string' ? node['id'] : undefined;
      out.push({
        pageId,
        componentId,
        version,
        ...(viewId ? { viewId } : {}),
        ...(nodeId ? { nodeId } : {}),
        path: `${path}/component`,
        ...(isRecord(component['props'])
          ? { props: { ...(component['props'] as Record<string, unknown>) } }
          : {}),
      });
    }
    if (isRecord(component) && Array.isArray(component['children'])) {
      for (const [index, child] of component['children'].entries()) {
        collectFromNode(child, `${path}/component/children/${index}`, componentId, pageId, viewId, out);
      }
    }
    return;
  }
  if (Array.isArray(node['children'])) {
    for (const [index, child] of node['children'].entries()) {
      collectFromNode(child, `${path}/children/${index}`, componentId, pageId, viewId, out);
    }
  }
}

/**
 * 查找页面中引用指定组件（component_id）的所有节点，用于组件升级/删除影响分析。
 */
export function findComponentReferences(
  document: UiDefinition,
  componentId: string,
): ComponentReferenceRecord[] {
  const result: ComponentReferenceRecord[] = [];
  const views = Array.isArray(document.views) ? document.views : [];
  for (const [viewIndex, view] of views.entries()) {
    if (!isRecord(view) || !view['layout']) {
      continue;
    }
    const viewId = typeof view['view_id'] === 'string' ? view['view_id'] : undefined;
    collectFromNode(view['layout'] as LayoutNode, `/views/${viewIndex}/layout`, componentId, document.page_id, viewId, result);
  }
  if (document.layout) {
    collectFromNode(document.layout, '/layout', componentId, document.page_id, undefined, result);
  }
  return result;
}

export function findComponentReferenceNodeIds(document: UiDefinition, componentId: string): string[] {
  return findComponentReferences(document, componentId)
    .map((record) => record.nodeId)
    .filter((nodeId): nodeId is string => typeof nodeId === 'string');
}
