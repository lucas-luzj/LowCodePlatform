import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { parseRenderPlan, inspectRenderPlanLayout, MAX_LAYOUT_DEPTH } from '../src/ui-runtime/renderer';

const REPO_ROOT = path.resolve(process.cwd(), '../..');
const SAMPLES_DIR = path.join(REPO_ROOT, 'definitions/schemas/ui/samples');

function readSample(name: string): Record<string, unknown> {
  return JSON.parse(readFileSync(path.join(SAMPLES_DIR, name), 'utf8')) as Record<string, unknown>;
}

function clone<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T;
}

describe('Render Plan 解析与校验', () => {
  it('合法固定 JSON Render Plan 通过校验并返回 plan', () => {
    const plan = readSample('render-plan.valid.json');
    const result = parseRenderPlan(plan);
    expect(result.valid).toBe(true);
    expect(result.diagnostics).toEqual([]);
    expect(result.plan?.page_id).toBe('sales_order_list');
    expect(result.plan?.root_layout.type).toBe('stack');
  });

  it('支持 JSON 字符串输入并拒绝非法 JSON', () => {
    const raw = readFileSync(path.join(SAMPLES_DIR, 'render-plan.valid.json'), 'utf8');
    const parsed = parseRenderPlan(raw);
    expect(parsed.valid).toBe(true);
    expect(parsed.plan?.page_id).toBe('sales_order_list');

    const bad = parseRenderPlan('{not json');
    expect(bad.valid).toBe(false);
    expect(bad.diagnostics[0]?.code).toBe('INVALID_RENDER_PLAN_JSON');

    const notObject = parseRenderPlan(123);
    expect(notObject.valid).toBe(false);
    expect(notObject.diagnostics[0]?.code).toBe('INVALID_TYPE');
  });

  it('拒绝 plan_version 与 ABI 版本不匹配', () => {
    const wrongVersion = clone(readSample('render-plan.valid.json'));
    wrongVersion['plan_version'] = '2.0.0';
    const versionResult = parseRenderPlan(wrongVersion);
    expect(versionResult.valid).toBe(false);
    expect(versionResult.diagnostics.some((d) => d.code === 'INVALID_PLAN_VERSION')).toBe(true);

    const wrongAbi = readSample('render-plan.invalid-abi-version.json');
    const abiResult = parseRenderPlan(wrongAbi);
    expect(abiResult.valid).toBe(false);
    expect(abiResult.diagnostics.some((d) => d.code === 'UNSUPPORTED_ABI')).toBe(true);
  });

  it('拒绝未解析组件与包含 error 诊断的 Render Plan', () => {
    const unresolved = parseRenderPlan(readSample('render-plan.invalid-unresolved-component.json'));
    expect(unresolved.valid).toBe(false);
    expect(unresolved.diagnostics.some((d) => d.code === 'UNRESOLVED_COMPONENT')).toBe(true);

    const blocked = parseRenderPlan(readSample('render-plan.invalid-error-diagnostic.json'));
    expect(blocked.valid).toBe(false);
    expect(blocked.diagnostics.some((d) => d.code === 'RENDER_PLAN_BLOCKED')).toBe(true);
  });

  it('拒绝非法布局节点 type', () => {
    const plan = clone(readSample('render-plan.valid.json'));
    const root = plan['root_layout'] as Record<string, unknown>;
    root['type'] = 'absolute';
    const result = parseRenderPlan(plan);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'INVALID_LAYOUT_TYPE')).toBe(true);
  });

  it('拒绝重复节点 id', () => {
    const plan = clone(readSample('render-plan.valid.json'));
    const root = plan['root_layout'] as { children: Array<Record<string, unknown>> };
    const first = root.children[0];
    const second = root.children[1];
    expect(first).toBeDefined();
    expect(second).toBeDefined();
    if (first && second) {
      second['id'] = first['id'];
    }
    const result = parseRenderPlan(plan);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'DUPLICATE_NODE_ID')).toBe(true);
  });

  it('拒绝布局树循环引用', () => {
    const plan = clone(readSample('render-plan.valid.json'));
    const cyclic: Record<string, unknown> = { type: 'stack', id: 'cycle_root', children: [] };
    (cyclic['children'] as unknown[]).push(cyclic);
    plan['root_layout'] = cyclic;
    const result = parseRenderPlan(plan);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'LAYOUT_CYCLE_DETECTED')).toBe(true);
  });

  it('拒绝超过深度上限的布局树', () => {
    let node: Record<string, unknown> = { type: 'stack', children: [] };
    for (let i = 0; i < MAX_LAYOUT_DEPTH + 5; i += 1) {
      node = { type: 'stack', children: [node] };
    }
    const plan = clone(readSample('render-plan.valid.json'));
    plan['root_layout'] = node;
    const result = parseRenderPlan(plan);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'LAYOUT_DEPTH_EXCEEDED')).toBe(true);
  });

  it('拒绝超过节点数量上限的布局树', () => {
    const leaf = { type: 'stack', props: { gap: 4 }, children: [] };
    const groups = Array.from({ length: 11 }, (_, groupIndex) => ({
      type: 'stack',
      id: `group_${groupIndex}`,
      children: Array.from({ length: 200 }, () => ({ ...leaf })),
    }));
    const plan = clone(readSample('render-plan.valid.json'));
    plan['root_layout'] = { type: 'stack', id: 'huge_root', children: groups };
    const result = parseRenderPlan(plan);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'LAYOUT_NODE_LIMIT_EXCEEDED')).toBe(true);
  });

  it('inspectRenderPlanLayout 可独立检查布局结构', () => {
    const diagnostics = inspectRenderPlanLayout({
      type: 'grid',
      id: 'dup',
      children: [{ type: 'grid', id: 'dup', children: [] }],
    });
    expect(diagnostics.some((d) => d.code === 'DUPLICATE_NODE_ID')).toBe(true);
  });
});
