import { describe, expect, it } from 'vitest';
import type {
  ComponentAbi,
  ComponentManifest,
  RenderPlan,
  UiDefinition,
} from '../src/shared/contracts';
import {
  RENDER_PLAN_VERSION,
  SUPPORTED_RUNTIME_ABI,
  UI_SCHEMA_VERSION,
  validateComponentAbi,
  validateComponentManifest,
  validateRenderPlan,
  validateUiDefinition,
} from '../src/shared/contracts';

const HASH = `sha256:${'a'.repeat(64)}`;

describe('TypeScript 契约类型与校验器一致性', () => {
  it('最小 UiDefinition 类型化对象通过校验', () => {
    const definition: UiDefinition = {
      schema_version: UI_SCHEMA_VERSION,
      page_id: 'demo_page',
      title: '示例页面',
      version: 1,
      route: { path: '/demo' },
      views: [
        {
          view_id: 'main_view',
          data_source: {
            binding_id: 'main_binding',
            source: { type: 'bqm_query', query_id: 'demo_query', query_version: 1 },
          },
          layout: {
            type: 'stack',
            props: { direction: 'vertical', gap: 8 },
            children: [
              {
                type: 'component',
                id: 'title_text',
                component: {
                  component_id: 'core.text',
                  version: '1.0.0',
                  props: { text: 'Hello' },
                },
              },
            ],
          },
        },
      ],
      layout: {
        type: 'grid',
        props: { columns: 2, gap: 16 },
        children: [
          { type: 'flex', props: { direction: 'row' }, children: [] },
          {
            type: 'component',
            component: {
              component_id: 'core.text',
              version: '1.0.0',
              props: { text: 'form9' },
            },
          },
        ],
      },
      interactions: [
        {
          interaction_id: 'open_demo',
          trigger: { type: 'click', source_node_id: 'title_text' },
          action: {
            type: 'navigation',
            target: { mode: 'push', page_id: 'demo_detail' },
          },
        },
      ],
      context: {
        slots: [{ name: 'current_user', source: 'current_user', required: true }],
      },
    };
    const result = validateUiDefinition(definition);
    expect(result.diagnostics).toEqual([]);
    expect(result.valid).toBe(true);
  });

  it('最小 RenderPlan 类型化对象通过校验', () => {
    const plan: RenderPlan = {
      plan_version: RENDER_PLAN_VERSION,
      page_id: 'demo_page',
      revision: 1,
      root_layout: {
        type: 'component',
        component: { component_id: 'core.text', version: '1.0.0', props: { text: 'ok' } },
      },
      components: [
        {
          registry_key: 'core.text@1.0.0',
          component_id: 'core.text',
          version: '1.0.0',
          abi_version: SUPPORTED_RUNTIME_ABI,
          package_hash: HASH,
        },
      ],
      bindings: [],
      interactions: [],
      diagnostics: [{ severity: 'info', code: 'COMPILED', message: '编译完成' }],
    };
    const result = validateRenderPlan(plan);
    expect(result.diagnostics).toEqual([]);
    expect(result.valid).toBe(true);
  });

  it('最小 ComponentManifest 类型化对象通过校验', () => {
    const manifest: ComponentManifest = {
      component_id: 'core.text',
      version: '1.0.0',
      author: { name: 'form9 core' },
      package_hash: HASH,
      signature: {
        algorithm: 'ed25519',
        key_id: 'core-key-1',
        value: 'c2lnbmF0dXJlLWRlbW8tdmFsdWUtMDAwMDAwMDAwMDAw',
      },
      permissions: ['render'],
      capabilities: ['display'],
      network_access: { allowed: false },
      data_bindings: { supported_kinds: [] },
      supported_runtime_abi: SUPPORTED_RUNTIME_ABI,
      props_schema: {
        type: 'object',
        properties: {
          text: { type: 'string', max_length: 2000 },
          variant: { type: 'enum', enum: ['body', 'heading'] },
        },
        required: ['text'],
      },
    };
    const result = validateComponentManifest(manifest);
    expect(result.diagnostics).toEqual([]);
    expect(result.valid).toBe(true);
  });

  it('最小 ComponentAbi 类型化对象通过校验', () => {
    const abi: ComponentAbi = {
      abi_version: '1.0',
      prop_types: {
        text: { type: 'string' },
        tone: { type: 'enum', enum: ['primary', 'secondary'] },
        columns: {
          type: 'array',
          items: {
            type: 'object',
            properties: {
              field_id: { type: 'string', format: 'identifier' },
              title: { type: 'string', nullable: true },
            },
            required: ['field_id'],
          },
        },
        value: { type: 'union', any_of: [{ type: 'string' }, { type: 'number' }] },
      },
      limits: { max_props: 64, max_prop_depth: 4, max_children: 200 },
    };
    const result = validateComponentAbi(abi);
    expect(result.diagnostics).toEqual([]);
    expect(result.valid).toBe(true);
  });

  it('必填字段缺失或类型错误时产出诊断', () => {
    const result = validateUiDefinition({ schema_version: '0.9.0', page_id: 'Bad-Id', views: [] });
    expect(result.valid).toBe(false);
    const codes = result.diagnostics.map((d) => d.code);
    expect(codes).toContain('INVALID_SCHEMA_VERSION');
    expect(codes).toContain('INVALID_FORMAT');
    expect(codes).toContain('MISSING_FIELD');
    expect(codes).toContain('VALUE_OUT_OF_RANGE');
  });
});
