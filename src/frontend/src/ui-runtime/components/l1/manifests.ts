import type { ComponentManifest } from '../../../shared/contracts';
import { createBuiltinManifest } from '../../component-registry/manifest-helpers';

const TEXT_MANIFEST = createBuiltinManifest({
  component_id: 'core.text',
  description: '文本展示组件',
  package_hash: 'sha256:1111111111111111111111111111111111111111111111111111111111111111',
  permissions: ['render'],
  capabilities: ['display'],
  props_schema: {
    type: 'object',
    properties: {
      text: { type: 'string', max_length: 4000 },
      variant: { type: 'enum', enum: ['body', 'heading', 'subheading', 'caption'] },
      tone: { type: 'enum', enum: ['default', 'muted', 'danger', 'success', 'warning'] },
    },
    required: ['text'],
  },
});

const CONTAINER_MANIFEST = createBuiltinManifest({
  component_id: 'core.container',
  description: '容器布局组件',
  permissions: ['render'],
  capabilities: ['container'],
  props_schema: {
    type: 'object',
    properties: {
      title: { type: 'string', max_length: 200 },
      description: { type: 'string', max_length: 1000 },
      padded: { type: 'boolean', default: true },
      tone: { type: 'enum', enum: ['default', 'muted'] },
    },
  },
});

const BUTTON_MANIFEST = createBuiltinManifest({
  component_id: 'core.button',
  description: '按钮组件',
  package_hash: 'sha256:3333333333333333333333333333333333333333333333333333333333333333',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input', 'navigation'],
  props_schema: {
    type: 'object',
    properties: {
      label: { type: 'string', max_length: 200 },
      tone: { type: 'enum', enum: ['primary', 'secondary', 'danger', 'ghost'] },
      type: { type: 'enum', enum: ['button', 'submit', 'reset'] },
      disabled: { type: 'boolean', default: false },
      loading: { type: 'boolean', default: false },
      interaction_id: { type: 'string', max_length: 100 },
      aria_label: { type: 'string', max_length: 200 },
    },
    required: ['label'],
  },
});

const INPUT_MANIFEST = createBuiltinManifest({
  component_id: 'core.input',
  description: '单行输入框组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input'],
  props_schema: {
    type: 'object',
    properties: {
      value: {
        type: 'union',
        any_of: [{ type: 'string', max_length: 4000 }, { type: 'number' }],
        nullable: true,
      },
      label: { type: 'string', max_length: 200 },
      placeholder: { type: 'string', max_length: 200 },
      type: { type: 'enum', enum: ['text', 'password', 'email', 'number', 'search', 'tel', 'url'] },
      disabled: { type: 'boolean', default: false },
      readonly: { type: 'boolean', default: false },
      required: { type: 'boolean', default: false },
      error: { type: 'string', max_length: 500 },
      name: { type: 'string', max_length: 100 },
      aria_label: { type: 'string', max_length: 200 },
    },
  },
});

const SELECT_MANIFEST = createBuiltinManifest({
  component_id: 'core.select',
  description: '下拉选择组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input', 'selection'],
  props_schema: {
    type: 'object',
    properties: {
      value: {
        type: 'union',
        any_of: [{ type: 'string' }, { type: 'number' }],
        nullable: true,
      },
      options: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            value: {
              type: 'union',
              any_of: [{ type: 'string' }, { type: 'number' }],
            },
            label: { type: 'string', max_length: 200 },
            disabled: { type: 'boolean' },
          },
          required: ['value', 'label'],
        },
      },
      label: { type: 'string', max_length: 200 },
      placeholder: { type: 'string', max_length: 200 },
      disabled: { type: 'boolean', default: false },
      readonly: { type: 'boolean', default: false },
      required: { type: 'boolean', default: false },
      error: { type: 'string', max_length: 500 },
      name: { type: 'string', max_length: 100 },
      aria_label: { type: 'string', max_length: 200 },
    },
    required: ['options'],
  },
});

const DATE_PICKER_MANIFEST = createBuiltinManifest({
  component_id: 'core.date_picker',
  description: '日期选择组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input', 'date'],
  props_schema: {
    type: 'object',
    properties: {
      value: { type: 'string', max_length: 32 },
      label: { type: 'string', max_length: 200 },
      min: { type: 'string', max_length: 32 },
      max: { type: 'string', max_length: 32 },
      disabled: { type: 'boolean', default: false },
      readonly: { type: 'boolean', default: false },
      required: { type: 'boolean', default: false },
      error: { type: 'string', max_length: 500 },
      name: { type: 'string', max_length: 100 },
      aria_label: { type: 'string', max_length: 200 },
    },
  },
});

const CHECKBOX_MANIFEST = createBuiltinManifest({
  component_id: 'core.checkbox',
  description: '复选框组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input', 'selection'],
  props_schema: {
    type: 'object',
    properties: {
      checked: { type: 'boolean', default: false },
      label: { type: 'string', max_length: 200 },
      disabled: { type: 'boolean', default: false },
      readonly: { type: 'boolean', default: false },
      indeterminate: { type: 'boolean', default: false },
      name: { type: 'string', max_length: 100 },
      value: { type: 'string', max_length: 200 },
      aria_label: { type: 'string', max_length: 200 },
    },
  },
});

const RADIO_MANIFEST = createBuiltinManifest({
  component_id: 'core.radio',
  description: '单选框组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['input', 'selection'],
  props_schema: {
    type: 'object',
    properties: {
      value: {
        type: 'union',
        any_of: [{ type: 'string' }, { type: 'number' }],
        nullable: true,
      },
      option_value: {
        type: 'union',
        any_of: [{ type: 'string' }, { type: 'number' }],
      },
      label: { type: 'string', max_length: 200 },
      name: { type: 'string', max_length: 100 },
      disabled: { type: 'boolean', default: false },
      readonly: { type: 'boolean', default: false },
      aria_label: { type: 'string', max_length: 200 },
    },
    required: ['option_value'],
  },
});

const TABS_MANIFEST = createBuiltinManifest({
  component_id: 'core.tabs',
  description: '标签页组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['tabs', 'navigation'],
  props_schema: {
    type: 'object',
    properties: {
      tabs: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            id: { type: 'string', max_length: 100 },
            label: { type: 'string', max_length: 200 },
            disabled: { type: 'boolean' },
          },
          required: ['id', 'label'],
        },
      },
      active: { type: 'string', max_length: 100 },
      aria_label: { type: 'string', max_length: 200 },
    },
    required: ['tabs'],
  },
});

const DIALOG_MANIFEST = createBuiltinManifest({
  component_id: 'core.dialog',
  description: '对话框组件',
  permissions: ['render', 'input', 'focus'],
  capabilities: ['overlay', 'feedback'],
  props_schema: {
    type: 'object',
    properties: {
      open: { type: 'boolean', default: false },
      title: { type: 'string', max_length: 200 },
      closable: { type: 'boolean', default: true },
      size: { type: 'enum', enum: ['sm', 'md', 'lg'] },
      aria_label: { type: 'string', max_length: 200 },
    },
  },
});

const ALERT_MANIFEST = createBuiltinManifest({
  component_id: 'core.alert',
  description: '提示消息组件',
  permissions: ['render'],
  capabilities: ['feedback', 'display'],
  props_schema: {
    type: 'object',
    properties: {
      tone: { type: 'enum', enum: ['info', 'success', 'warning', 'error'] },
      title: { type: 'string', max_length: 200 },
      message: { type: 'string', max_length: 2000 },
      dismissible: { type: 'boolean', default: false },
    },
  },
});

export const L1_MANIFESTS: ComponentManifest[] = [
  TEXT_MANIFEST,
  CONTAINER_MANIFEST,
  BUTTON_MANIFEST,
  INPUT_MANIFEST,
  SELECT_MANIFEST,
  DATE_PICKER_MANIFEST,
  CHECKBOX_MANIFEST,
  RADIO_MANIFEST,
  TABS_MANIFEST,
  DIALOG_MANIFEST,
  ALERT_MANIFEST,
];
