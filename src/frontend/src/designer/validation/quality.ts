import type { Diagnostic, DiagnosticSeverity, UiDefinition } from '../../shared/contracts';
import { checkContrast, designTokens, resolveThemeName } from '../../shared/design-tokens';
import { isRecord } from '../workbench/document-utils';
import { buildPathIndex, finalizeDiagnostics } from './diagnostics-utils';
import type { DesignerValidationOptions, DesignerValidationReport } from './types';

const SOURCE = 'design-quality';

const INTERACTIVE_COMPONENTS = new Set([
  'core.button',
  'core.input',
  'core.select',
  'core.date_picker',
  'core.checkbox',
  'core.radio',
  'core.tabs',
  'data.pagination',
  'data.data_list',
  'data.business_list',
]);

const FORM_COMPONENTS = new Set([
  'core.input',
  'core.select',
  'core.date_picker',
  'core.checkbox',
  'core.radio',
]);

const TEXT_COMPONENTS = new Set(['core.text', 'data.field_display']);

const DEFAULT_MAX_TEXT_LENGTH = 200;
const DEFAULT_MAX_FORM_FIELDS = 10;
const DEFAULT_MAX_GRID_COLUMNS = 4;
const MOBILE_SAFE_WIDTH = 360;
const BREAKPOINT_KEYS = ['sm', 'md', 'lg', 'xl'];

function push(
  diagnostics: Diagnostic[],
  severity: DiagnosticSeverity,
  code: string,
  message: string,
  path: string,
): void {
  diagnostics.push({ severity, code, message, path, source: SOURCE });
}

function parseLength(value: unknown): number | null {
  if (typeof value === 'number' && Number.isFinite(value)) {
    return value;
  }
  if (typeof value === 'string') {
    const match = /^\s*(\d+(?:\.\d+)?)\s*(px)?\s*$/i.exec(value);
    if (match && match[1]) {
      const parsed = Number(match[1]);
      return Number.isFinite(parsed) ? parsed : null;
    }
  }
  return null;
}

function hasCommandAction(action: unknown): boolean {
  if (!isRecord(action)) {
    return false;
  }
  if (action['type'] === 'command') {
    return true;
  }
  if (action['type'] === 'composition' && Array.isArray(action['steps'])) {
    return action['steps'].some((step) => hasCommandAction(step));
  }
  return false;
}

function hasFeedbackDefinition(value: unknown): boolean {
  if (!isRecord(value)) {
    return false;
  }
  return Object.values(value).some((entry) => isRecord(entry));
}

function hasResultHandlingHint(value: unknown): boolean {
  if (!isRecord(value)) {
    return false;
  }
  for (const branch of Object.values(value)) {
    if (!isRecord(branch)) {
      continue;
    }
    if (hasFeedbackDefinition(branch['feedback'])) {
      return true;
    }
    if (typeof branch['message'] === 'string' && branch['message'].trim().length > 0) {
      return true;
    }
    if (isRecord(branch['navigation'])) {
      return true;
    }
    if (Array.isArray(branch['refresh_bindings']) && branch['refresh_bindings'].length > 0) {
      return true;
    }
    if (branch['close_dialog'] === true) {
      return true;
    }
  }
  return false;
}

function allBreakpointsHidden(responsive: unknown): boolean {
  if (!Array.isArray(responsive) || responsive.length < BREAKPOINT_KEYS.length) {
    return false;
  }
  const hiddenByBreakpoint = new Map<string, boolean>();
  for (const item of responsive) {
    if (!isRecord(item) || typeof item['breakpoint'] !== 'string') {
      continue;
    }
    const props = isRecord(item['props']) ? item['props'] : {};
    const hidden = item['hidden'] === true || props['visible'] === false;
    hiddenByBreakpoint.set(item['breakpoint'], hidden);
  }
  return BREAKPOINT_KEYS.every((key) => hiddenByBreakpoint.get(key) === true);
}

interface QualityOptions {
  minTouchTarget: number;
  maxFormFields: number;
  maxTextLength: number;
  theme: string;
}

interface TraversalState {
  diagnostics: Diagnostic[];
  options: QualityOptions;
  formCounts: Map<string, number>;
}

function checkResponsiveOverrides(
  state: TraversalState,
  node: Record<string, unknown>,
  path: string,
): void {
  const responsive = node['responsive'];
  if (!Array.isArray(responsive)) {
    return;
  }
  if (allBreakpointsHidden(responsive)) {
    push(
      state.diagnostics,
      'warning',
      'INVISIBLE_COMPONENT',
      '节点在所有断点下均被隐藏，页面中不会显示',
      `${path}/responsive`,
    );
  }
  for (const [index, item] of responsive.entries()) {
    if (!isRecord(item)) {
      continue;
    }
    const props = isRecord(item['props']) ? item['props'] : {};
    for (const key of ['height', 'min_height', 'minHeight', 'control_height', 'touch_target']) {
      if (props[key] === undefined) {
        continue;
      }
      const size = parseLength(props[key]);
      if (size !== null && size < state.options.minTouchTarget) {
        push(
          state.diagnostics,
          'warning',
          'TOUCH_TARGET_TOO_SMALL',
          `响应式覆盖属性 ${key}=${String(props[key])} 小于最小触控区域 ${state.options.minTouchTarget}px`,
          `${path}/responsive/${index}/props/${key}`,
        );
      }
    }
    if (props['width'] !== undefined) {
      const width = parseLength(props['width']);
      if (width !== null && width > MOBILE_SAFE_WIDTH) {
        push(
          state.diagnostics,
          'warning',
          'HORIZONTAL_SCROLL_RISK',
          `响应式覆盖固定宽度 ${width}px 超过移动端安全宽度 ${MOBILE_SAFE_WIDTH}px`,
          `${path}/responsive/${index}/props/width`,
        );
      }
    }
  }
}

function checkComponentNode(
  state: TraversalState,
  node: Record<string, unknown>,
  path: string,
): void {
  const component = node['component'];
  if (!isRecord(component)) {
    return;
  }
  const componentId = typeof component['component_id'] === 'string' ? component['component_id'] : '';
  const props = isRecord(component['props']) ? component['props'] : {};
  const propsPath = `${path}/component/props`;

  // 不可见组件：visible:false / 空文本 / 空按钮标签
  if (props['visible'] === false) {
    push(
      state.diagnostics,
      'warning',
      'INVISIBLE_COMPONENT',
      `组件 ${componentId} 设置 visible=false，运行时不可见`,
      `${propsPath}/visible`,
    );
  }
  if (TEXT_COMPONENTS.has(componentId) && typeof props['text'] === 'string' && props['text'].trim().length === 0) {
    push(
      state.diagnostics,
      'warning',
      'INVISIBLE_COMPONENT',
      `组件 ${componentId} 文本内容为空，用户不可见`,
      `${propsPath}/text`,
    );
  }
  if (componentId === 'core.button' && typeof props['label'] === 'string' && props['label'].trim().length === 0) {
    push(
      state.diagnostics,
      'warning',
      'INVISIBLE_COMPONENT',
      '按钮 label 为空，用户无法识别操作',
      `${propsPath}/label`,
    );
  }

  // 内容溢出启发式：超长文本 / 固定宽度与文本长度冲突
  const textValue = typeof props['text'] === 'string' ? props['text'] : undefined;
  if (textValue !== undefined && textValue.length > state.options.maxTextLength) {
    push(
      state.diagnostics,
      'warning',
      'CONTENT_OVERFLOW',
      `文本长度 ${textValue.length} 超过建议上限 ${state.options.maxTextLength}，存在溢出风险`,
      `${propsPath}/text`,
    );
  }
  if (textValue !== undefined && props['width'] !== undefined) {
    const width = parseLength(props['width']);
    if (width !== null && width > 0 && textValue.length * 8 > width * 2.5) {
      push(
        state.diagnostics,
        'warning',
        'CONTENT_OVERFLOW',
        `文本长度 ${textValue.length} 与固定宽度 ${width}px 冲突，可能溢出容器`,
        `${propsPath}/width`,
      );
    }
  }
  if (props['width'] !== undefined) {
    const width = parseLength(props['width']);
    if (width !== null && width > MOBILE_SAFE_WIDTH) {
      push(
        state.diagnostics,
        'warning',
        'HORIZONTAL_SCROLL_RISK',
        `组件固定宽度 ${width}px 超过移动端安全宽度 ${MOBILE_SAFE_WIDTH}px，可能引发横向滚动`,
        `${propsPath}/width`,
      );
    }
  }

  // 移动端表格降级策略检查
  if (['data.data_list', 'data.business_list'].includes(componentId) && props['view_mode'] === 'table') {
    const responsive = Array.isArray(node['responsive']) ? node['responsive'] : [];
    const hasCardFallback = responsive.some((item) => {
      if (!isRecord(item)) {
        return false;
      }
      const overrideProps = isRecord(item['props']) ? item['props'] : {};
      return overrideProps['view_mode'] === 'cards' || overrideProps['view_mode'] === 'card';
    });
    if (!hasCardFallback) {
      push(
        state.diagnostics,
        'warning',
        'HORIZONTAL_SCROLL_RISK',
        '表格固定为 table 视图且未配置移动端卡片降级，移动端可能横向滚动',
        `${propsPath}/view_mode`,
      );
    }
  }

  // 点击区域不足
  if (INTERACTIVE_COMPONENTS.has(componentId)) {
    for (const key of ['height', 'min_height', 'minHeight', 'control_height', 'touch_target']) {
      if (props[key] === undefined) {
        continue;
      }
      const size = parseLength(props[key]);
      if (size !== null && size < state.options.minTouchTarget) {
        push(
          state.diagnostics,
          'warning',
          'TOUCH_TARGET_TOO_SMALL',
          `交互控件 ${componentId} 的 ${key}=${String(props[key])} 小于最小触控区域 ${state.options.minTouchTarget}px`,
          `${propsPath}/${key}`,
        );
      }
    }
    if (props['size'] === 'sm' || props['size'] === 'xs') {
      push(
        state.diagnostics,
        'warning',
        'TOUCH_TARGET_TOO_SMALL',
        `交互控件 ${componentId} 使用 ${String(props['size'])} 尺寸，可能小于最小触控区域`,
        `${propsPath}/size`,
      );
    }
  }

  // 对比度检查（基于 token / WCAG）
  const fgKey = props['color'] !== undefined ? 'color' : props['text_color'] !== undefined ? 'text_color' : undefined;
  const bgKey =
    props['background_color'] !== undefined
      ? 'background_color'
      : props['background'] !== undefined
        ? 'background'
        : props['bg'] !== undefined
          ? 'bg'
          : undefined;
  if (fgKey) {
    const foreground = props[fgKey];
    const background = bgKey ? props[bgKey] : 'bgSurface';
    const result = checkContrast(foreground, background, { theme: state.options.theme });
    if (result && !result.passes) {
      push(
        state.diagnostics,
        'warning',
        'CONTRAST_INSUFFICIENT',
        `组件 ${componentId} 前景/背景对比度 ${result.ratio.toFixed(2)} 低于 WCAG 阈值 ${result.threshold}`,
        `${propsPath}/${fgKey}`,
      );
    }
  }

  // 空容器组件
  if (componentId === 'core.container') {
    const children = component['children'];
    const hasChildren = Array.isArray(children) && children.length > 0;
    const hasTitle = typeof props['title'] === 'string' && props['title'].trim().length > 0;
    const hasDescription = typeof props['description'] === 'string' && props['description'].trim().length > 0;
    if (!hasChildren && !hasTitle && !hasDescription) {
      push(
        state.diagnostics,
        'info',
        'EMPTY_CONTAINER',
        '容器组件既无子节点也无标题/说明，运行时为空容器',
        `${path}/component`,
      );
    }
  }
}

function traverse(
  state: TraversalState,
  raw: unknown,
  path: string,
  viewKey: string,
): void {
  if (!isRecord(raw)) {
    return;
  }
  const type = raw['type'];
  if (typeof type !== 'string') {
    return;
  }
  if (type === 'component') {
    const component = raw['component'];
    if (isRecord(component)) {
      const componentId = component['component_id'];
      if (typeof componentId === 'string' && FORM_COMPONENTS.has(componentId)) {
        state.formCounts.set(viewKey, (state.formCounts.get(viewKey) ?? 0) + 1);
      }
    }
    checkComponentNode(state, raw, path);
    checkResponsiveOverrides(state, raw, path);
    if (isRecord(component) && Array.isArray(component['children'])) {
      for (const [index, child] of component['children'].entries()) {
        traverse(state, child, `${path}/component/children/${index}`, viewKey);
      }
    }
    return;
  }
  if (type === 'stack' || type === 'grid' || type === 'flex') {
    checkResponsiveOverrides(state, raw, path);
    const props = isRecord(raw['props']) ? raw['props'] : {};
    const children = Array.isArray(raw['children']) ? raw['children'] : [];
    if (children.length === 0) {
      push(
        state.diagnostics,
        'warning',
        'EMPTY_CONTAINER',
        `布局容器 ${type} 为空，未包含任何子节点`,
        path,
      );
    }
    if (type === 'grid') {
      const columns = props['columns'];
      if (typeof columns === 'number' && columns > DEFAULT_MAX_GRID_COLUMNS) {
        push(
          state.diagnostics,
          'warning',
          'HORIZONTAL_SCROLL_RISK',
          `网格列数 ${columns} 超过建议上限 ${DEFAULT_MAX_GRID_COLUMNS}，窄屏存在横向滚动风险`,
          `${path}/props/columns`,
        );
      }
      const minColumnWidth = props['min_column_width'];
      if (typeof minColumnWidth === 'number' && minColumnWidth > MOBILE_SAFE_WIDTH) {
        push(
          state.diagnostics,
          'warning',
          'HORIZONTAL_SCROLL_RISK',
          `网格最小列宽 ${minColumnWidth}px 超过移动端安全宽度 ${MOBILE_SAFE_WIDTH}px`,
          `${path}/props/min_column_width`,
        );
      }
    }
    if (type === 'stack' && typeof props['gap'] === 'number' && props['gap'] < 0) {
      push(
        state.diagnostics,
        'warning',
        'FORM_DENSITY_HIGH',
        'Stack gap 为负数，控件可能重叠',
        `${path}/props/gap`,
      );
    }
    for (const [index, child] of children.entries()) {
      traverse(state, child, `${path}/children/${index}`, viewKey);
    }
  }
}

function checkInteractions(state: TraversalState, document: UiDefinition): void {
  const interactions = Array.isArray(document.interactions) ? document.interactions : [];
  for (const [index, raw] of interactions.entries()) {
    if (!isRecord(raw)) {
      continue;
    }
    if (!hasCommandAction(raw['action'])) {
      continue;
    }
    const hasFeedback = hasFeedbackDefinition(raw['feedback']);
    const hasResultHandling = hasResultHandlingHint(raw['result_handling']);
    if (!hasFeedback && !hasResultHandling) {
      push(
        state.diagnostics,
        'warning',
        'OPERATION_FEEDBACK_MISSING',
        '命令交互缺少 feedback 或 result_handling 提示，用户无法获知执行结果',
        `/interactions/${index}`,
      );
    }
  }
}

/**
 * 收集设计质量诊断（原始 Diagnostic，路径已可定位到节点/属性）。
 */
export function collectDesignQualityDiagnostics(
  document: UiDefinition | unknown,
  options: DesignerValidationOptions = {},
): Diagnostic[] {
  if (!isRecord(document)) {
    return [];
  }
  const doc = document as unknown as UiDefinition;
  const themeName = resolveThemeName(
    isRecord(doc.presentation) && typeof doc.presentation.theme === 'string'
      ? doc.presentation.theme
      : options.theme,
  );
  const state: TraversalState = {
    diagnostics: [],
    options: {
      minTouchTarget: options.minTouchTarget ?? designTokens.touchTarget.min,
      maxFormFields: options.maxFormFields ?? DEFAULT_MAX_FORM_FIELDS,
      maxTextLength: options.maxTextLength ?? DEFAULT_MAX_TEXT_LENGTH,
      theme: themeName,
    },
    formCounts: new Map<string, number>(),
  };

  const views = Array.isArray(doc.views) ? doc.views : [];
  for (const [viewIndex, view] of views.entries()) {
    if (!isRecord(view)) {
      continue;
    }
    const viewKey = `/views/${viewIndex}`;
    if (view['layout']) {
      traverse(state, view['layout'], `${viewKey}/layout`, viewKey);
    }
    const formCount = state.formCounts.get(viewKey) ?? 0;
    if (formCount > state.options.maxFormFields) {
      push(
        state.diagnostics,
        'warning',
        'FORM_DENSITY_HIGH',
        `视图包含 ${formCount} 个表单控件，超过建议上限 ${state.options.maxFormFields}，表单密度过高`,
        `${viewKey}/layout`,
      );
    }
  }
  if (doc.layout && isRecord(doc.layout)) {
    traverse(state, doc.layout, '/layout', '/layout');
    const formCount = state.formCounts.get('/layout') ?? 0;
    if (formCount > state.options.maxFormFields) {
      push(
        state.diagnostics,
        'warning',
        'FORM_DENSITY_HIGH',
        `页面布局包含 ${formCount} 个表单控件，超过建议上限 ${state.options.maxFormFields}，表单密度过高`,
        '/layout',
      );
    }
  }
  checkInteractions(state, doc);
  return state.diagnostics;
}

/**
 * 运行设计质量检查，返回与 validateDesignerDocument 一致的诊断报告
 * （level error/warning/info + code + path + message + 可选 fix + nodeId/propertyPath）。
 */
export function runDesignQualityChecks(
  document: UiDefinition | unknown,
  options: DesignerValidationOptions = {},
): DesignerValidationReport {
  if (!isRecord(document)) {
    const diagnostics = [
      {
        severity: 'error' as const,
        level: 'error' as const,
        code: 'INVALID_DOCUMENT',
        message: 'UI Definition 必须为对象',
        path: '',
        source: options.source ?? SOURCE,
        nodeId: '$page',
        propertyPath: '/',
      },
    ];
    return { valid: false, diagnostics, errorCount: 1, warningCount: 0, infoCount: 0 };
  }
  const doc = document as unknown as UiDefinition;
  const raw = collectDesignQualityDiagnostics(doc, options);
  const entries = buildPathIndex(doc);
  const diagnostics = finalizeDiagnostics(raw, entries, options.source ?? SOURCE);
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
