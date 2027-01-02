<script setup lang="ts">
import { computed, watch } from 'vue';
import type { CSSProperties } from 'vue';
import type { ConditionRef, DisplayRule, LayoutNode } from '../../shared/contracts';
import ComponentHost from './ComponentHost.vue';
import type { ComponentEventPayload } from './types';
import { createRuntimeDiagnostic, injectDiagnosticsReporter } from './diagnostics';

const props = defineProps<{
  node: LayoutNode;
  conditionEvaluator?: (condition: ConditionRef) => boolean;
  displayRules?: DisplayRule[];
}>();
const emit = defineEmits<{ 'component-event': [payload: ComponentEventPayload] }>();

const diagnostics = injectDiagnosticsReporter();
const reportedConditionDiagnostics = new Set<string>();
const visibility = computed(() => {
  const condition = props.node.visible_when;
  if (!condition) {
    return { visible: true as const };
  }
  if (!props.conditionEvaluator) {
    return {
      visible: false as const,
      diagnostic: createRuntimeDiagnostic(
        'CONDITION_UNRESOLVED',
        '节点可见性条件没有注册解析器，节点已隐藏',
        props.node.id ? `/root_layout/${props.node.id}/visible_when` : '/root_layout/visible_when',
      ),
    };
  }
  try {
    return { visible: props.conditionEvaluator(condition) };
  } catch (error) {
    const rawCode =
      typeof error === 'object' && error !== null && 'code' in error && typeof error.code === 'string'
        ? error.code
        : '';
    const code = /^[A-Z][A-Z0-9_]{0,99}$/.test(rawCode)
      ? rawCode
      : 'CONDITION_EVALUATION_FAILED';
    return {
      visible: false as const,
      diagnostic: createRuntimeDiagnostic(
        code,
        '节点可见性条件求值失败，节点已隐藏。',
        props.node.id ? `/root_layout/${props.node.id}/visible_when` : '/root_layout/visible_when',
      ),
    };
  }
});
watch(
  visibility,
  (result) => {
    const diagnostic = 'diagnostic' in result ? result.diagnostic : undefined;
    if (!diagnostic) {
      return;
    }
    const key = `${diagnostic.code}|${diagnostic.path ?? ''}|${diagnostic.message}`;
    if (reportedConditionDiagnostics.has(key)) {
      return;
    }
    reportedConditionDiagnostics.add(key);
    diagnostics?.report(diagnostic);
  },
  { immediate: true },
);
const reportedDisplayRuleDiagnostics = new Set<string>();
const displayState = computed(() => {
  let hasShowRule = false;
  let showRequested = false;
  let hideRequested = false;
  let hasEnableRule = false;
  let enableRequested = false;
  let disableRequested = false;
  let required = false;
  let readonly = false;
  const ruleDiagnostics = [] as ReturnType<typeof createRuntimeDiagnostic>[];

  for (const rule of props.displayRules ?? []) {
    const matches = rule.target === props.node.id
      || (props.node.type === 'component' && rule.target === props.node.component.component_id);
    if (!matches) {
      continue;
    }

    if (rule.effect === 'show') hasShowRule = true;
    if (rule.effect === 'enable') hasEnableRule = true;

    let active = false;
    let failed = false;
    try {
      if (!props.conditionEvaluator) {
        throw Object.assign(new Error('条件解析器未注册'), { code: 'CONDITION_UNRESOLVED' });
      }
      active = props.conditionEvaluator(rule.condition);
    } catch (error) {
      failed = true;
      const rawCode =
        typeof error === 'object' && error !== null && 'code' in error && typeof error.code === 'string'
          ? error.code
          : '';
      const code = /^[A-Z][A-Z0-9_]{0,99}$/.test(rawCode)
        ? rawCode
        : 'CONDITION_EVALUATION_FAILED';
      ruleDiagnostics.push(createRuntimeDiagnostic(
        code,
        '显示规则条件求值失败，已按安全限制处理目标节点。',
        `/presentation/display_rules/${rule.rule_id}`,
      ));
    }

    if (!active && !failed) {
      continue;
    }

    switch (rule.effect) {
      case 'show':
        if (failed) hideRequested = true;
        else showRequested = true;
        break;
      case 'hide':
        hideRequested = true;
        break;
      case 'enable':
        if (failed) disableRequested = true;
        else enableRequested = true;
        break;
      case 'disable':
        disableRequested = true;
        break;
      case 'require':
        required = true;
        break;
      case 'readonly':
        readonly = true;
        break;
    }
  }

  const staticallyDisabled = props.node.type === 'component'
    && props.node.component.props?.['disabled'] === true;
  return {
    visible: hideRequested ? false : hasShowRule ? showRequested : true,
    disabled: disableRequested
      ? true
      : hasEnableRule
        ? !enableRequested || staticallyDisabled
        : undefined,
    required: required ? true : undefined,
    readonly: readonly ? true : undefined,
    diagnostics: ruleDiagnostics,
  };
});

watch(
  displayState,
  (result) => {
    for (const diagnostic of result.diagnostics) {
      const key = `${diagnostic.code}|${diagnostic.path ?? ''}|${diagnostic.message}`;
      if (reportedDisplayRuleDiagnostics.has(key)) {
        continue;
      }
      reportedDisplayRuleDiagnostics.add(key);
      diagnostics?.report(diagnostic);
    }
  },
  { immediate: true },
);

const visible = computed(() => visibility.value.visible && displayState.value.visible);
const effectiveComponentRef = computed(() => {
  if (props.node.type !== 'component') {
    return null;
  }
  const state = displayState.value;
  if (state.disabled === undefined && state.required === undefined && state.readonly === undefined) {
    return props.node.component;
  }
  return {
    ...props.node.component,
    props: {
      ...(props.node.component.props ?? {}),
      ...(state.disabled !== undefined ? { disabled: state.disabled } : {}),
      ...(state.required !== undefined ? { required: true } : {}),
      ...(state.readonly !== undefined ? { readonly: true } : {}),
    },
  };
});

const ALIGN_MAP: Record<string, string> = {
  start: 'flex-start',
  center: 'center',
  end: 'flex-end',
  stretch: 'stretch',
  baseline: 'baseline',
};

const JUSTIFY_MAP: Record<string, string> = {
  start: 'flex-start',
  center: 'center',
  end: 'flex-end',
  between: 'space-between',
  around: 'space-around',
  evenly: 'space-evenly',
};

function px(value: number | undefined): string | undefined {
  return value === undefined ? undefined : `${value}px`;
}

const stackStyle = computed<CSSProperties>(() => {
  if (props.node.type !== 'stack') {
    return {};
  }
  const layoutProps = props.node.props ?? {};
  return {
    display: 'flex',
    flexDirection: layoutProps.direction === 'horizontal' ? 'row' : 'column',
    gap: px(layoutProps.gap ?? 8),
    padding: px(layoutProps.padding ?? 0),
    alignItems: layoutProps.align ? ALIGN_MAP[layoutProps.align] : undefined,
    justifyContent: layoutProps.justify ? JUSTIFY_MAP[layoutProps.justify] : undefined,
    flexWrap: layoutProps.wrap ? 'wrap' : 'nowrap',
  };
});

const gridStyle = computed<CSSProperties>(() => {
  if (props.node.type !== 'grid') {
    return {};
  }
  const layoutProps = props.node.props ?? {};
  const columns = layoutProps.columns ?? 1;
  const template = layoutProps.min_column_width
    ? `repeat(auto-fit, minmax(${layoutProps.min_column_width}px, 1fr))`
    : `repeat(${columns}, minmax(0, 1fr))`;
  return {
    display: 'grid',
    gridTemplateColumns: template,
    gap: px(layoutProps.gap ?? 8),
    rowGap: px(layoutProps.row_gap ?? layoutProps.gap ?? 8),
    padding: px(layoutProps.padding ?? 0),
    alignItems: layoutProps.align ? ALIGN_MAP[layoutProps.align] : undefined,
  };
});

const flexStyle = computed<CSSProperties>(() => {
  if (props.node.type !== 'flex') {
    return {};
  }
  const layoutProps = props.node.props ?? {};
  return {
    display: 'flex',
    flexDirection: layoutProps.direction ?? 'row',
    flexWrap: layoutProps.wrap ?? 'nowrap',
    justifyContent: layoutProps.justify ? JUSTIFY_MAP[layoutProps.justify] : undefined,
    alignItems: layoutProps.align ? ALIGN_MAP[layoutProps.align] : undefined,
    gap: px(layoutProps.gap ?? 8),
    padding: px(layoutProps.padding ?? 0),
    flexGrow: layoutProps.grow,
    flexShrink: layoutProps.shrink,
    flexBasis: layoutProps.basis,
  };
});

function readSpan(child: LayoutNode): number | undefined {
  const raw = (child as unknown as Record<string, unknown>)['span'];
  if (typeof raw === 'number' && Number.isInteger(raw) && raw >= 1 && raw <= 24) {
    return raw;
  }
  return undefined;
}

function cellStyle(child: LayoutNode): CSSProperties | undefined {
  const span = readSpan(child);
  return span ? { gridColumn: `span ${span}`, minWidth: 0 } : { minWidth: 0 };
}

function childKey(child: LayoutNode, index: number): string {
  return child.id ?? `node-${index}`;
}
</script>

<template>
  <template v-if="visible">
  <div v-if="node.type === 'stack'" class="f9-layout-stack" :style="stackStyle">
    <LayoutNodeRenderer
      v-for="(child, index) in node.children"
      :key="childKey(child, index)"
      :node="child"
      :condition-evaluator="conditionEvaluator"
      :display-rules="displayRules"
      @component-event="emit('component-event', $event)"
    />
  </div>
  <div v-else-if="node.type === 'grid'" class="f9-layout-grid" :style="gridStyle">
    <div
      v-for="(child, index) in node.children"
      :key="childKey(child, index)"
      class="f9-layout-grid__cell"
      :style="cellStyle(child)"
    >
      <LayoutNodeRenderer :node="child" :condition-evaluator="conditionEvaluator" :display-rules="displayRules" @component-event="emit('component-event', $event)" />
    </div>
  </div>
  <div v-else-if="node.type === 'flex'" class="f9-layout-flex" :style="flexStyle">
    <LayoutNodeRenderer
      v-for="(child, index) in node.children"
      :key="childKey(child, index)"
      :node="child"
      :condition-evaluator="conditionEvaluator"
      :display-rules="displayRules"
      @component-event="emit('component-event', $event)"
    />
  </div>
  <ComponentHost
    v-else-if="node.type === 'component'"
    :node_id="node.id"
    :component-ref="effectiveComponentRef ?? node.component"
    @component-event="emit('component-event', $event)"
  >
    <template v-if="node.component.children && node.component.children.length > 0" #children>
      <LayoutNodeRenderer
        v-for="(child, index) in node.component.children"
        :key="childKey(child, index)"
        :node="child"
        :condition-evaluator="conditionEvaluator"
        :display-rules="displayRules"
        @component-event="emit('component-event', $event)"
      />
    </template>
  </ComponentHost>
  <div v-else class="f9-layout-unknown" role="alert">未知布局节点类型</div>
  </template>
</template>

<style scoped>
.f9-layout-stack,
.f9-layout-grid,
.f9-layout-flex {
  min-width: 0;
  box-sizing: border-box;
}

.f9-layout-grid__cell {
  min-width: 0;
}

.f9-layout-unknown {
  padding: var(--f9-space-sm);
  border: 1px dashed var(--f9-color-danger);
  color: var(--f9-color-danger);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-sm);
}
</style>
