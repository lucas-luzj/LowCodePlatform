import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { beforeEach, describe, expect, it } from 'vitest';
import type { LayoutNode, UiDefinition } from '../src/shared/contracts';
import {
  runDesignQualityChecks,
  validateDesignerDocument,
} from '../src/designer/validation';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import {
  createBlankDocument,
  createComponentNode,
  createLayoutNode,
} from '../src/designer/workbench';

function docWithChildren(children: LayoutNode[]): UiDefinition {
  const doc = createBlankDocument();
  const view = doc.views[0];
  if (view && view.layout.type !== 'component') {
    view.layout.children = children;
  }
  return doc;
}

function codes(report: { diagnostics: Array<{ code: string }> }): string[] {
  return report.diagnostics.map((d) => d.code);
}

describe('C5-05 设计质量检查', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('内容溢出：超长文本与固定宽度冲突产生可定位 warning 与修复建议', () => {
    const longText = createComponentNode('core.text', '1.0.0', { text: '长'.repeat(240) }, { id: 'long_text' });
    const fixedWidth = createComponentNode(
      'core.text',
      '1.0.0',
      { text: '这是一段较长的说明文字用于触发宽度冲突', width: 40 },
      { id: 'narrow_text' },
    );
    const report = runDesignQualityChecks(docWithChildren([longText, fixedWidth]));
    expect(report.valid).toBe(true);
    const overflow = report.diagnostics.filter((d) => d.code === 'CONTENT_OVERFLOW');
    expect(overflow.length).toBeGreaterThanOrEqual(2);
    const longDiag = overflow.find((d) => d.nodeId === 'long_text');
    expect(longDiag).toBeDefined();
    expect(longDiag?.level).toBe('warning');
    expect(longDiag?.path).toContain('/views/0/layout/children/0/component/props/text');
    expect(longDiag?.message).toContain('溢出');
    expect(longDiag?.fix?.label).toBeTruthy();
    const narrowDiag = overflow.find((d) => d.nodeId === 'narrow_text');
    expect(narrowDiag?.path).toContain('/component/props/width');
  });

  it('不可见组件：visible:false、空文本、空按钮标签与全断点隐藏均被检出', () => {
    const emptyText = createComponentNode('core.text', '1.0.0', { text: '   ' }, { id: 'empty_text' });
    const hiddenNode = createComponentNode('core.text', '1.0.0', { text: '隐藏', visible: false }, { id: 'hidden_text' });
    const emptyButton = createComponentNode('core.button', '1.0.0', { label: '' }, { id: 'empty_button' });
    const allHidden = createComponentNode('core.text', '1.0.0', { text: '全隐藏' }, { id: 'all_hidden' });
    allHidden.responsive = [
      { breakpoint: 'sm', hidden: true },
      { breakpoint: 'md', hidden: true },
      { breakpoint: 'lg', hidden: true },
      { breakpoint: 'xl', hidden: true },
    ];
    const report = runDesignQualityChecks(docWithChildren([emptyText, hiddenNode, emptyButton, allHidden]));
    const invisible = report.diagnostics.filter((d) => d.code === 'INVISIBLE_COMPONENT');
    expect(invisible.length).toBeGreaterThanOrEqual(4);
    expect(invisible.some((d) => d.nodeId === 'empty_text' && (d.path ?? '').endsWith('/props/text'))).toBe(true);
    expect(invisible.some((d) => d.nodeId === 'hidden_text' && (d.path ?? '').endsWith('/props/visible'))).toBe(true);
    expect(invisible.some((d) => d.nodeId === 'empty_button' && (d.path ?? '').endsWith('/props/label'))).toBe(true);
    expect(invisible.some((d) => d.nodeId === 'all_hidden' && (d.path ?? '').endsWith('/responsive'))).toBe(true);
  });

  it('空容器：空布局容器与空核心容器均产生诊断', () => {
    const emptyStack = createLayoutNode('stack', { id: 'empty_stack', children: [] });
    const emptyContainer = createComponentNode('core.container', '1.0.0', {}, { id: 'empty_container' });
    const report = runDesignQualityChecks(docWithChildren([emptyStack, emptyContainer]));
    const empty = report.diagnostics.filter((d) => d.code === 'EMPTY_CONTAINER');
    expect(empty.some((d) => d.nodeId === 'empty_stack' && d.level === 'warning')).toBe(true);
    expect(empty.some((d) => d.nodeId === 'empty_container' && d.level === 'info')).toBe(true);
    expect(empty.every((d) => Boolean(d.fix?.label))).toBe(true);
  });

  it('横向滚动风险：Grid 列数超限、最小列宽过大、固定宽度与未降级表格', () => {
    const wideGrid = createLayoutNode('grid', {
      id: 'wide_grid',
      props: { columns: 6, gap: 8, min_column_width: 420 },
      children: [createComponentNode('core.text', '1.0.0', { text: '单元格' }, { id: 'cell_text' })],
    });
    const wideComponent = createComponentNode('core.text', '1.0.0', { text: '固定宽度', width: 600 }, { id: 'wide_text' });
    const tableList = createComponentNode(
      'data.data_list',
      '1.0.0',
      {
        binding_id: 'orders_binding',
        columns: [{ field_id: 'order_no', title: '订单号' }],
        view_mode: 'table',
      },
      { id: 'fixed_table' },
    );
    const businessList = createComponentNode(
      'data.business_list',
      '1.0.0',
      {
        binding_id: 'business_orders_binding',
        columns: [{ field_id: 'order_no', title: '订单号' }],
        view_mode: 'table',
      },
      { id: 'business_fixed_table' },
    );
    const report = runDesignQualityChecks(docWithChildren([wideGrid, wideComponent, tableList, businessList]));
    const scroll = report.diagnostics.filter((d) => d.code === 'HORIZONTAL_SCROLL_RISK');
    expect(scroll.some((d) => d.nodeId === 'wide_grid' && (d.path ?? '').endsWith('/props/columns'))).toBe(true);
    expect(scroll.some((d) => d.nodeId === 'wide_grid' && (d.path ?? '').endsWith('/props/min_column_width'))).toBe(true);
    expect(scroll.some((d) => d.nodeId === 'wide_text' && (d.path ?? '').endsWith('/props/width'))).toBe(true);
    expect(scroll.some((d) => d.nodeId === 'fixed_table' && (d.path ?? '').endsWith('/props/view_mode'))).toBe(true);
    expect(scroll.some((d) => d.nodeId === 'business_fixed_table' && (d.path ?? '').endsWith('/props/view_mode'))).toBe(true);

    // 配置了 sm 卡片降级后不再报表格横向滚动风险
    tableList.responsive = [{ breakpoint: 'sm', props: { view_mode: 'cards' } }];
    businessList.responsive = [{ breakpoint: 'sm', props: { view_mode: 'cards' } }];
    const fixedReport = runDesignQualityChecks(docWithChildren([tableList, businessList]));
    expect(
      fixedReport.diagnostics.some(
        (d) => d.code === 'HORIZONTAL_SCROLL_RISK' && ['fixed_table', 'business_fixed_table'].includes(d.nodeId ?? ''),
      ),
    ).toBe(false);
  });

  it('点击区域不足：交互控件显式尺寸或响应式覆盖小于 44px 时告警', () => {
    const smallButton = createComponentNode('core.button', '1.0.0', { label: '提交', height: 24 }, { id: 'small_btn' });
    const smallInput = createComponentNode('core.input', '1.0.0', { size: 'sm' }, { id: 'small_input' });
    const responsiveButton = createComponentNode('core.button', '1.0.0', { label: '响应式按钮' }, { id: 'resp_btn' });
    responsiveButton.responsive = [{ breakpoint: 'sm', props: { height: 20 } }];
    const report = runDesignQualityChecks(docWithChildren([smallButton, smallInput, responsiveButton]));
    const touch = report.diagnostics.filter((d) => d.code === 'TOUCH_TARGET_TOO_SMALL');
    expect(touch.some((d) => d.nodeId === 'small_btn' && (d.path ?? '').endsWith('/props/height'))).toBe(true);
    expect(touch.some((d) => d.nodeId === 'small_input' && (d.path ?? '').endsWith('/props/size'))).toBe(true);
    expect(
      touch.some(
        (d) => d.nodeId === 'resp_btn' && (d.path ?? '').endsWith('/responsive/0/props/height'),
      ),
    ).toBe(true);
    expect(touch.every((d) => d.fix?.label?.includes('44px'))).toBe(true);
  });

  it('对比度不足：基于 token 颜色计算 WCAG 对比度并定位到颜色属性', () => {
    const lowContrast = createComponentNode(
      'core.text',
      '1.0.0',
      { text: '低对比文本', color: '#eeeeee', background_color: '#ffffff' },
      { id: 'low_contrast' },
    );
    const tokenContrast = createComponentNode(
      'core.text',
      '1.0.0',
      { text: 'Token 低对比', color: 'warning', background_color: 'bgSurface' },
      { id: 'token_contrast' },
    );
    const report = runDesignQualityChecks(docWithChildren([lowContrast, tokenContrast]));
    const contrast = report.diagnostics.filter((d) => d.code === 'CONTRAST_INSUFFICIENT');
    expect(contrast.some((d) => d.nodeId === 'low_contrast' && (d.path ?? '').endsWith('/props/color'))).toBe(true);
    expect(contrast.some((d) => d.nodeId === 'token_contrast')).toBe(true);
    expect(contrast.every((d) => d.level === 'warning' && d.message.includes('WCAG'))).toBe(true);
  });

  it('表单密度过高：同一视图表单控件数量超过阈值时告警', () => {
    const inputs = Array.from({ length: 12 }, (_item, index) =>
      createComponentNode('core.input', '1.0.0', { label: `字段${index}` }, { id: `field_${index}` }),
    );
    const report = runDesignQualityChecks(docWithChildren(inputs));
    const density = report.diagnostics.filter((d) => d.code === 'FORM_DENSITY_HIGH');
    expect(density).toHaveLength(1);
    expect(density[0]?.path).toBe('/views/0/layout');
    expect(density[0]?.level).toBe('warning');
    expect(density[0]?.message).toContain('12');
    expect(density[0]?.fix?.label).toBeTruthy();

    const customThreshold = runDesignQualityChecks(docWithChildren(inputs.slice(0, 5)), { maxFormFields: 4 });
    expect(codes(customThreshold)).toContain('FORM_DENSITY_HIGH');
  });

  it('操作反馈缺失：command 交互无 feedback/result_handling 时告警，补充后消除', () => {
    const doc = docWithChildren([
      createComponentNode('core.button', '1.0.0', { label: '提交' }, { id: 'submit_btn' }),
    ]);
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
    const report = runDesignQualityChecks(doc);
    const missing = report.diagnostics.find((d) => d.code === 'OPERATION_FEEDBACK_MISSING');
    expect(missing).toBeDefined();
    expect(missing?.level).toBe('warning');
    expect(missing?.path).toBe('/interactions/0');
    expect(missing?.fix?.label).toContain('feedback');

    doc.interactions[0] = {
      ...doc.interactions[0]!,
      feedback: { confirm: { title: '提交', message: '确认提交？' } },
    };
    const fixedReport = runDesignQualityChecks(doc);
    expect(fixedReport.diagnostics.some((d) => d.code === 'OPERATION_FEEDBACK_MISSING')).toBe(false);
  });

  it('validateDesignerDocument 默认接入质量检查，且可通过 designQuality:false 关闭', () => {
    const doc = docWithChildren([
      createComponentNode('core.text', '1.0.0', { text: '长'.repeat(220) }, { id: 'long_text' }),
    ]);
    const withQuality = validateDesignerDocument(doc);
    expect(withQuality.valid).toBe(true);
    expect(withQuality.diagnostics.some((d) => d.code === 'CONTENT_OVERFLOW')).toBe(true);
    const overflow = withQuality.diagnostics.find((d) => d.code === 'CONTENT_OVERFLOW');
    expect(overflow?.level).toBe('warning');
    expect(overflow?.nodeId).toBe('long_text');
    expect(overflow?.propertyPath).toBe('/component/props/text');
    expect(overflow?.fix?.label).toBeTruthy();

    const withoutQuality = validateDesignerDocument(doc, { designQuality: false });
    expect(withoutQuality.diagnostics.some((d) => d.code === 'CONTENT_OVERFLOW')).toBe(false);
    expect(withoutQuality.valid).toBe(true);
  });
});

const FRONTEND_DIR = process.cwd();
const SCANNED_EXTENSIONS = new Set(['.ts', '.vue', '.js', '.css', '.html']);
const DANGEROUS_PATTERNS: Array<{ name: string; pattern: RegExp }> = [
  { name: 'eval 调用', pattern: /\beval\s*\(/ },
  { name: 'new Function', pattern: /\bnew\s+Function\b/ },
  { name: 'Function 构造调用', pattern: /\bFunction\s*\(/ },
  { name: '动态 import()', pattern: /\bimport\s*\(/ },
  { name: 'CommonJS require()', pattern: /\brequire\s*\(/ },
  { name: 'v-html 指令', pattern: /\bv-html\b/ },
  { name: 'innerHTML 赋值', pattern: /\.innerHTML\s*=/ },
  { name: 'document.write', pattern: /document\.write\s*\(/ },
  { name: 'javascript: 伪协议', pattern: /javascript\s*:/i },
  { name: 'setTimeout 字符串参数', pattern: /setTimeout\s*\(\s*['"`]/ },
];

function walkFiles(dir: string, out: string[]): void {
  for (const entry of readdirSync(dir)) {
    const full = path.join(dir, entry);
    const stat = statSync(full);
    if (stat.isDirectory()) {
      if (entry === 'node_modules' || entry === 'dist' || entry === 'coverage') {
        continue;
      }
      walkFiles(full, out);
    } else if (SCANNED_EXTENSIONS.has(path.extname(entry))) {
      out.push(full);
    }
  }
}

describe('C5 安全约束', () => {
  const targetDirs = [
    path.join(FRONTEND_DIR, 'src/ui-runtime/responsive'),
    path.join(FRONTEND_DIR, 'src/designer/preview'),
    path.join(FRONTEND_DIR, 'src/shared/design-tokens'),
  ];
  const sourceFiles: string[] = [];
  for (const dir of targetDirs) {
    walkFiles(dir, sourceFiles);
  }

  it('responsive / preview / design-tokens 下不包含 eval / new Function / 动态 import 等可执行注入入口', () => {
    expect(sourceFiles.length).toBeGreaterThan(0);
    const violations: string[] = [];
    for (const file of sourceFiles) {
      const content = readFileSync(file, 'utf8');
      const relative = path.relative(FRONTEND_DIR, file).replace(/\\/g, '/');
      for (const { name, pattern } of DANGEROUS_PATTERNS) {
        if (pattern.test(content)) {
          violations.push(`${relative}: 命中 ${name}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('响应式与预览模块不引用数据库驱动或后端实现', () => {
    const forbiddenImports = /from\s+['"](pg|postgres|mysql2?|sqlite3?|mongodb|@prisma\/client|typeorm|knex)['"]/;
    const violations: string[] = [];
    for (const file of sourceFiles) {
      const content = readFileSync(file, 'utf8');
      if (forbiddenImports.test(content)) {
        violations.push(path.relative(FRONTEND_DIR, file).replace(/\\/g, '/'));
      }
    }
    expect(violations).toEqual([]);
  });
});
