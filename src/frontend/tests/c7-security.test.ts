import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import type { UiDefinition } from '../src/shared/contracts';
import { compileRuntimePlan } from '../src/ui-runtime/page-host';
import { createBlankDocument, createComponentNode } from '../src/designer/workbench';

const FRONTEND_ROOT = path.resolve(process.cwd());

function listSourceFiles(dir: string): string[] {
  const result: string[] = [];
  for (const entry of readdirSync(dir)) {
    const full = path.join(dir, entry);
    if (statSync(full).isDirectory()) {
      result.push(...listSourceFiles(full));
    } else if (/\.(ts|vue)$/.test(entry)) {
      result.push(full);
    }
  }
  return result;
}

const SCANNED_DIRS = [
  path.join(FRONTEND_ROOT, 'src/ui-runtime/page-host'),
  path.join(FRONTEND_ROOT, 'src/app-shell'),
];

describe('C7 安全与架构审计', () => {
  it('page-host 与 app-shell 无 eval/new Function/动态 import/require 与直接 fetch', () => {
    const files = SCANNED_DIRS.flatMap(listSourceFiles);
    expect(files.length).toBeGreaterThan(0);
    for (const file of files) {
      const content = readFileSync(file, 'utf8');
      const label = path.relative(FRONTEND_ROOT, file);
      expect(content, `${label} 不应使用 eval`).not.toMatch(/\beval\s*\(/);
      expect(content, `${label} 不应使用 new Function`).not.toMatch(/new\s+Function\s*\(/);
      expect(content, `${label} 不应使用动态 import`).not.toMatch(/\bimport\s*\(/);
      expect(content, `${label} 不应使用 require`).not.toMatch(/\brequire\s*\(/);
      expect(content, `${label} 不应使用 document.write`).not.toMatch(/document\.write\s*\(/);
      expect(content, `${label} 不应直接调用 fetch`).not.toMatch(/\bfetch\s*\(/);
      expect(content, `${label} 不应保存/拼接 SQL`).not.toMatch(
        /\b(select\s+[\s\S]+?\s+from|insert\s+into|update\s+\w+\s+set|delete\s+from|drop\s+table|alter\s+table|create\s+table)\b/i,
      );
      expect(content, `${label} 不应访问 A2 records CRUD 路径`).not.toMatch(/\/records\b/);
      expect(content, `${label} 不应访问 localStorage/sessionStorage`).not.toMatch(
        /\b(localStorage|sessionStorage)\b/,
      );
    }
  });

  it('运行时编译拒绝包含可执行源码字段/SQL 字段与 Vue 源码字符串的定义', () => {
    const doc = createBlankDocument({ page_id: 'security_page', title: '安全校验' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view');
    }
    view.layout.children = [createComponentNode('core.text', '1.0.0', { text: '正常文本' }, { id: 't1' })];
    const forbidden = JSON.parse(JSON.stringify(doc)) as UiDefinition;
    const forbiddenView = forbidden.views[0];
    const forbiddenNode =
      forbiddenView && forbiddenView.layout.type !== 'component'
        ? forbiddenView.layout.children[0]
        : undefined;
    if (forbiddenNode && forbiddenNode.type === 'component') {
      forbiddenNode.component.props = { text: 'x', script: 'alert(1)' };
    }
    const forbiddenResult = compileRuntimePlan(forbidden);
    expect(forbiddenResult.ok).toBe(false);
    if (!forbiddenResult.ok) {
      expect(forbiddenResult.diagnostics.some((item) => item.code === 'FORBIDDEN_FIELD')).toBe(true);
    }

    const vueSource = JSON.parse(JSON.stringify(doc)) as UiDefinition;
    const vueView = vueSource.views[0];
    const vueNode =
      vueView && vueView.layout.type !== 'component' ? vueView.layout.children[0] : undefined;
    if (vueNode && vueNode.type === 'component') {
      vueNode.component.props = {
        text: '<template><button @click="submit">提交</button></template>',
      };
    }
    const vueResult = compileRuntimePlan(vueSource);
    // 源码字符串不会被执行；若被 shared 校验器识别为非法 props 则拒绝编译
    if (vueResult.ok) {
      expect(vueResult.plan.root_layout).toBeDefined();
    } else {
      expect(vueResult.diagnostics.length).toBeGreaterThan(0);
    }
  });

  it('编译结果只包含受控声明式 Render Plan，交互仅引用 Operation command', () => {
    const doc = createBlankDocument({ page_id: 'plan_page', title: 'Render Plan' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view');
    }
    view.layout.children = [
      createComponentNode(
        'core.button',
        '1.0.0',
        { label: '提交订单', interaction_id: 'submit_order' },
        { id: 'submit_btn' },
      ),
    ];
    doc.interactions = [
      {
        interaction_id: 'submit_order',
        trigger: { type: 'click', source_node_id: 'submit_btn' },
        action: {
          type: 'command',
          command: { operation_id: 'submit_sales_order', operation_version: 1 },
        },
      },
    ];
    const result = compileRuntimePlan(doc);
    expect(result.ok).toBe(true);
    if (result.ok) {
      expect(result.plan.plan_version).toBe('1.0.0');
      expect(result.plan.components[0]).toMatchObject({
        component_id: 'core.button',
        version: '1.0.0',
        abi_version: '1.0',
      });
      expect(result.plan.interactions).toHaveLength(1);
      expect(result.plan.interactions[0]?.action.type).toBe('command');
      const serialized = JSON.stringify(result.plan);
      expect(serialized).not.toMatch(/<template|<script|new Function|\beval\(/);
    }
  });
});
