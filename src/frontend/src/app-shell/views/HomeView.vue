<script setup lang="ts">
import { RENDERER_CONTRACT_VERSION } from '../../ui-runtime/renderer';
import { SUPPORTED_RUNTIME_ABI, UI_SCHEMA_VERSION } from '../../shared/contracts';
import { designTokens } from '../../shared/design-tokens';
import { appRoutes } from '../router';

const statusItems = [
  { label: '契约类型与结构校验', detail: 'shared/contracts：UiDefinition / RenderPlan / ComponentManifest / ComponentAbi' },
  { label: '统一 API 客户端', detail: 'shared/api-client：认证头、X-Correlation-Id、部门头、超时与错误信封' },
  { label: 'Design Tokens', detail: 'shared/design-tokens：颜色 / 间距 / 字体 / 密度 / 断点' },
  { label: '运行时分层', detail: 'ui-runtime：renderer / component-registry / data-adapters / interaction-runtime / responsive / page-host' },
  { label: '设计器分层', detail: 'designer：workbench / structure-tree / canvas / property-panel / command-history / validation / preview' },
];

const environmentItems = [
  { label: 'UI Schema 版本', value: UI_SCHEMA_VERSION },
  { label: 'Render Plan 版本', value: RENDERER_CONTRACT_VERSION },
  { label: '运行时 ABI', value: SUPPORTED_RUNTIME_ABI },
  { label: '路由模式', value: 'Hash 路由（不依赖 vue-router）' },
  { label: '页面入口', value: '#/designer/{appCode}/{pageId} · #/runtime/{appCode}/{pageId} · #/tasks' },
];

const densityEntries = Object.entries(designTokens.density);
</script>

<template>
  <section class="f9-home">
    <h1>form9 前端工程基线</h1>
    <p class="f9-lead">
      Vue 3 + TypeScript strict + Vite。页面由声明式 UI Definition / Render Plan 驱动，禁止任意脚本、动态代码执行与源码字段。
    </p>

    <div class="f9-grid">
      <article class="f9-card">
        <h2>已建立的工程能力</h2>
        <ul class="f9-status-list">
          <li v-for="item in statusItems" :key="item.label">
            <strong>{{ item.label }}</strong>
            <span>{{ item.detail }}</span>
          </li>
        </ul>
      </article>

      <article class="f9-card">
        <h2>路由入口</h2>
        <ul class="f9-route-list">
          <li v-for="route in appRoutes" :key="route.path">
            <code>#{{ route.path }}</code>
            <span>{{ route.title }} — {{ route.description }}</span>
          </li>
          <li>
            <code>#/designer/{appCode}/{pageId}</code>
            <span>打开可视化设计器（加载已保存定义，404 时创建空白页）</span>
          </li>
          <li>
            <code>#/runtime/{appCode}/{pageId}</code>
            <span>运行时页面宿主（渲染已保存定义，交互调用正式 Operation API）</span>
          </li>
          <li>
            <a href="#/tasks" data-home-link="tasks">#/tasks</a>
            <span>审批任务入口（加载当前主体待办 HumanTask，支持认领/完成/拒绝/转交）</span>
          </li>
          <li>
            <code>#/tasks/{appCode}</code>
            <span>按应用标识展示审批任务入口</span>
          </li>
        </ul>
      </article>

      <article class="f9-card">
        <h2>环境状态</h2>
        <ul class="f9-status-list">
          <li v-for="item in environmentItems" :key="item.label">
            <strong>{{ item.label }}</strong>
            <span>{{ item.value }}</span>
          </li>
        </ul>
      </article>

      <article class="f9-card">
        <h2>Design Tokens 预览</h2>
        <div class="f9-swatches">
          <span class="f9-swatch" :style="{ background: designTokens.color.primary }">primary</span>
          <span class="f9-swatch" :style="{ background: designTokens.color.success }">success</span>
          <span class="f9-swatch" :style="{ background: designTokens.color.warning }">warning</span>
          <span class="f9-swatch" :style="{ background: designTokens.color.danger }">danger</span>
        </div>
        <p class="f9-meta">
          断点：sm {{ designTokens.breakpoints.sm }}px / md {{ designTokens.breakpoints.md }}px / lg
          {{ designTokens.breakpoints.lg }}px / xl {{ designTokens.breakpoints.xl }}px
        </p>
        <p class="f9-meta">
          密度：<span v-for="[name, scale] in densityEntries" :key="name">{{ name }}（控件高 {{ scale.controlHeight }}px） </span>
        </p>
      </article>
    </div>
  </section>
</template>
