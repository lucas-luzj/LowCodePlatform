import type { ComponentManifest } from '../../../shared/contracts';
import { createBuiltinManifest } from '../../component-registry/manifest-helpers';

const FIELD_DISPLAY_MANIFEST = createBuiltinManifest({
  component_id: 'data.field_display',
  description: '字段只读展示组件',
  capabilities: ['display', 'data_display'],
  props_schema: {
    type: 'object',
    properties: {
      label: { type: 'string', max_length: 200 },
      value: {
        type: 'union',
        any_of: [{ type: 'string', max_length: 4000 }, { type: 'number' }, { type: 'boolean' }],
        nullable: true,
      },
      format: {
        type: 'enum',
        enum: ['plain_text', 'money', 'date', 'date_time', 'decimal', 'number', 'boolean'],
      },
      empty_text: { type: 'string', max_length: 100 },
      hide_label: { type: 'boolean', default: false },
    },
  },
});

const DATA_LIST_MANIFEST = createBuiltinManifest({
  component_id: 'data.data_list',
  description: 'BQM 绑定只读列表组件（表格 + 移动卡片视图）',
  package_hash: 'sha256:2222222222222222222222222222222222222222222222222222222222222222',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['data_display', 'data_list', 'pagination', 'selection'],
  props_schema: {
    type: 'object',
    properties: {
      binding_id: { type: 'string', max_length: 100 },
      title: { type: 'string', max_length: 200 },
      columns: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            field_id: { type: 'string', max_length: 150 },
            title: { type: 'string', max_length: 100 },
            format: { type: 'enum', enum: ['plain_text', 'money', 'date'] },
          },
          required: ['field_id'],
        },
      },
      rows: {
        type: 'array',
        items: { type: 'object', properties: {} },
      },
      loading: { type: 'boolean', default: false },
      error: { type: 'string', max_length: 1000, nullable: true },
      empty_text: { type: 'string', max_length: 200 },
      loading_text: { type: 'string', max_length: 200 },
      page_size: { type: 'integer', minimum: 1, maximum: 200, default: 20 },
      page: { type: 'integer', minimum: 1, default: 1 },
      total_count: { type: 'integer', minimum: 0, default: 0 },
      has_more: { type: 'boolean', default: false },
      view_mode: { type: 'enum', enum: ['auto', 'table', 'cards'] },
      row_key: { type: 'string', max_length: 100 },
      row_actions: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            id: { type: 'string', max_length: 100 },
            label: { type: 'string', max_length: 100 },
            tone: { type: 'enum', enum: ['primary', 'secondary', 'danger', 'ghost'] },
            disabled: { type: 'boolean' },
          },
          required: ['id', 'label'],
        },
      },
    },
  },
});

const BUSINESS_LIST_MANIFEST = createBuiltinManifest({
  component_id: 'data.business_list',
  description: '业务模块列表语义组件（使用受控 BQM 绑定与标准列表呈现）',
  permissions: DATA_LIST_MANIFEST.permissions,
  capabilities: DATA_LIST_MANIFEST.capabilities,
  props_schema: DATA_LIST_MANIFEST.props_schema,
});

const BUSINESS_FORM_MANIFEST = createBuiltinManifest({
  component_id: 'form.form',
  description: '通过 Operation Interaction 提交的业务表单组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input', 'data_display'],
  props_schema: {
    type: 'object',
    properties: {
      binding_id: { type: 'string', max_length: 100 },
      title: { type: 'string', max_length: 200 },
      fields: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            field_id: { type: 'string', max_length: 150 },
            type: { type: 'enum', enum: ['string', 'integer', 'decimal', 'boolean', 'date', 'datetime', 'uuid'] },
            label: { type: 'string', max_length: 200 },
            visible: { type: 'boolean' },
            readonly: { type: 'boolean' },
            required: { type: 'boolean' },
            placeholder: { type: 'string', max_length: 200 },
          },
          required: ['field_id'],
        },
      },
      initial_values: { type: 'object', properties: {} },
      loading: { type: 'boolean', default: false },
      error: { type: 'string', max_length: 1000, nullable: true },
      submit_label: { type: 'string', max_length: 100 },
      disabled: { type: 'boolean', default: false },
    },
    required: ['fields'],
  },
});

const BUSINESS_DETAIL_MANIFEST = createBuiltinManifest({
  component_id: 'detail.detail',
  description: '通过只读 BQM 绑定展示的业务详情组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['data_display', 'input'],
  props_schema: {
    type: 'object',
    properties: {
      binding_id: { type: 'string', max_length: 100 },
      title: { type: 'string', max_length: 200 },
      fields: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            field_id: { type: 'string', max_length: 150 },
            label: { type: 'string', max_length: 200 },
            format: { type: 'enum', enum: ['plain_text', 'money', 'date', 'date_time', 'decimal', 'number', 'boolean'] },
            group: { type: 'string', max_length: 150 },
            group_label: { type: 'string', max_length: 200 },
          },
          required: ['field_id'],
        },
      },
      record: { type: 'object', properties: {}, nullable: true, default: null },
      loading: { type: 'boolean', default: false },
      error: { type: 'string', max_length: 1000, nullable: true },
      empty_text: { type: 'string', max_length: 200 },
    },
    required: ['fields'],
  },
});

const PAGINATION_MANIFEST = createBuiltinManifest({
  component_id: 'data.pagination',
  description: '分页组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['pagination', 'navigation'],
  props_schema: {
    type: 'object',
    properties: {
      page: { type: 'integer', minimum: 1, default: 1 },
      page_size: { type: 'integer', minimum: 1, maximum: 200, default: 20 },
      total_count: { type: 'integer', minimum: 0, default: 0 },
      has_more: { type: 'boolean', default: false },
      aria_label: { type: 'string', max_length: 200 },
    },
  },
});

const EMPTY_STATE_MANIFEST = createBuiltinManifest({
  component_id: 'data.empty_state',
  description: '空状态组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['state', 'feedback'],
  props_schema: {
    type: 'object',
    properties: {
      title: { type: 'string', max_length: 200 },
      description: { type: 'string', max_length: 1000 },
      action_label: { type: 'string', max_length: 100 },
    },
  },
});

const LOADING_STATE_MANIFEST = createBuiltinManifest({
  component_id: 'data.loading_state',
  description: '加载状态组件',
  permissions: ['render'],
  capabilities: ['state', 'feedback'],
  props_schema: {
    type: 'object',
    properties: {
      label: { type: 'string', max_length: 200 },
      size: { type: 'enum', enum: ['sm', 'md', 'lg'] },
    },
  },
});

const ERROR_STATE_MANIFEST = createBuiltinManifest({
  component_id: 'data.error_state',
  description: '错误状态组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['state', 'feedback'],
  props_schema: {
    type: 'object',
    properties: {
      title: { type: 'string', max_length: 200 },
      message: { type: 'string', max_length: 2000 },
      code: { type: 'string', max_length: 100 },
      retry_label: { type: 'string', max_length: 100 },
      retryable: { type: 'boolean', default: true },
    },
  },
});

export const L2_MANIFESTS: ComponentManifest[] = [
  FIELD_DISPLAY_MANIFEST,
  DATA_LIST_MANIFEST,
  BUSINESS_LIST_MANIFEST,
  BUSINESS_FORM_MANIFEST,
  BUSINESS_DETAIL_MANIFEST,
  PAGINATION_MANIFEST,
  EMPTY_STATE_MANIFEST,
  LOADING_STATE_MANIFEST,
  ERROR_STATE_MANIFEST,
];
