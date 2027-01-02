import type { LayoutNode, RenderPlan } from '../../shared/contracts';
import type { BindingLoadState } from './types';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

interface FieldPermissionProjection {
  can_read?: boolean;
  can_write?: boolean;
}

function readFieldPermissions(data: unknown): Record<string, FieldPermissionProjection> | null {
  if (!isRecord(data) || !Object.prototype.hasOwnProperty.call(data, 'field_permissions')) {
    return null;
  }
  if (!isRecord(data['field_permissions'])) {
    return {};
  }

  const permissions: Record<string, FieldPermissionProjection> = {};
  for (const [fieldId, value] of Object.entries(data['field_permissions'])) {
    if (!isRecord(value)) {
      continue;
    }
    permissions[fieldId] = {
      can_read: value['can_read'] === true,
      can_write: value['can_write'] === true,
    };
  }
  return permissions;
}

function projectFields(
  fields: unknown,
  permissions: Record<string, FieldPermissionProjection>,
  mode: 'read' | 'form',
): unknown {
  if (!Array.isArray(fields)) {
    return fields;
  }

  return fields.flatMap((field) => {
    if (!isRecord(field) || typeof field['field_id'] !== 'string') {
      return [];
    }
    const permission = permissions[field['field_id']];
    if (!permission) {
      return [];
    }
    if (mode === 'read') {
      return permission.can_read ? [field] : [];
    }
    if (!permission.can_read && !permission.can_write) {
      return [];
    }
    return [{
      ...field,
      readonly: field['readonly'] === true || !permission.can_write,
    }];
  });
}

function projectReadableValues(
  values: Record<string, unknown>,
  permissions: Record<string, FieldPermissionProjection>,
): Record<string, unknown> {
  const projected: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(values)) {
    if (key === 'id' || key === 'version' || key === 'relations') {
      projected[key] = value;
      continue;
    }
    if (permissions[key]?.can_read === true) {
      projected[key] = value;
    }
  }
  return projected;
}

function normalizeRow(item: unknown): Record<string, unknown> {
  if (!isRecord(item)) {
    return {};
  }
  if (isRecord(item['data'])) {
    const merged: Record<string, unknown> = { ...item['data'] };
    if (item['id'] !== undefined) {
      merged['id'] = item['id'];
    }
    if (item['version'] !== undefined) {
      merged['version'] = item['version'];
    }
    if (item['relations'] !== undefined) {
      merged['relations'] = item['relations'];
    }
    return merged;
  }
  return item;
}

export function normalizeBindingRows(data: unknown): Array<Record<string, unknown>> {
  if (Array.isArray(data)) {
    return data.map(normalizeRow);
  }
  if (!isRecord(data)) {
    return [];
  }
  const rows = data['rows'];
  if (Array.isArray(rows)) {
    return rows.map(normalizeRow);
  }
  const items = data['items'];
  if (Array.isArray(items)) {
    return items.map(normalizeRow);
  }
  return [];
}

/**
 * 将注入数据源加载结果投影到绑定组件属性（当前支持列表、表单和详情业务组件）。
 * 仅补充展示数据，不修改页面定义、绑定语义或 Operation 调用。
 */
export function applyBindingDataToPlan(
  plan: RenderPlan,
  states: Record<string, BindingLoadState>,
): RenderPlan {
  if (Object.keys(states).length === 0) {
    return plan;
  }
  const cloned = JSON.parse(JSON.stringify(plan)) as RenderPlan;
  const visit = (node: LayoutNode): void => {
    if (node.type === 'component') {
      const props = { ...(node.component.props ?? {}) };
      const bindingId = props['binding_id'];
      if (typeof bindingId === 'string' && states[bindingId]) {
        const componentId = node.component.component_id;
        const state = states[bindingId];
        if (['data.data_list', 'data.business_list'].includes(componentId)) {
          const binding = plan.bindings.find((item) => item.binding_id === bindingId);
          if (binding?.pagination && binding.pagination.mode !== 'offset') {
            props['loading'] = false;
            props['error'] = 'LIST_PAGINATION_MODE_UNSUPPORTED';
            props['rows'] = [];
            props['has_more'] = false;
          } else if (state.status === 'loading') {
            props['loading'] = true;
            props['error'] = null;
          } else if (state.status === 'error' || state.status === 'forbidden') {
            props['loading'] = false;
            props['error'] = state.error ?? '数据加载失败';
          } else if (state.status === 'success' || state.status === 'empty') {
            props['loading'] = false;
            props['error'] = null;
            props['rows'] = normalizeBindingRows(state.data);
            const fieldPermissions = readFieldPermissions(state.data);
            if (fieldPermissions) {
              props['columns'] = projectFields(props['columns'], fieldPermissions, 'read');
            }
            const metadata = isRecord(state.data) ? state.data : {};
            if (Number.isInteger(metadata['page']) && (metadata['page'] as number) >= 1) {
              props['page'] = metadata['page'];
            }
            if (Number.isInteger(metadata['page_size']) && (metadata['page_size'] as number) >= 1) {
              props['page_size'] = metadata['page_size'];
            }
            if (Number.isInteger(metadata['total_count']) && (metadata['total_count'] as number) >= 0) {
              props['total_count'] = metadata['total_count'];
            }
            if (binding?.pagination?.mode === 'offset' && typeof metadata['has_more'] === 'boolean') {
              props['has_more'] = metadata['has_more'];
            } else {
              props['has_more'] = false;
              props['page'] = 1;
            }
          }
          node.component.props = props;
        } else if (componentId === 'form.form' || componentId === 'detail.detail') {
          if (state.status === 'loading') {
            props['loading'] = true;
            props['error'] = null;
          } else if (state.status === 'error' || state.status === 'forbidden') {
            props['loading'] = false;
            props['error'] = state.error ?? '数据加载失败';
          } else if (state.status === 'success' || state.status === 'empty') {
            const rows = normalizeBindingRows(state.data);
            const fieldPermissions = readFieldPermissions(state.data);
            if (fieldPermissions) {
              props['fields'] = projectFields(
                props['fields'],
                fieldPermissions,
                componentId === 'form.form' ? 'form' : 'read',
              );
            }
            props['loading'] = false;
            if (rows.length !== 1) {
              props['error'] = 'SINGLE_RECORD_BINDING_REQUIRED';
              if (componentId === 'form.form') props['initial_values'] = {};
              else props['record'] = null;
            } else {
              props['error'] = null;
              if (componentId === 'form.form') {
                props['initial_values'] = fieldPermissions
                  ? projectReadableValues(rows[0]!, fieldPermissions)
                  : rows[0];
              } else {
                props['record'] = fieldPermissions
                  ? projectReadableValues(rows[0]!, fieldPermissions)
                  : rows[0];
              }
            }
          }
          node.component.props = props;
        }
      }
      for (const child of node.component.children ?? []) {
        visit(child);
      }
      return;
    }
    for (const child of node.children) {
      visit(child);
    }
  };
  visit(cloned.root_layout);
  return cloned;
}
