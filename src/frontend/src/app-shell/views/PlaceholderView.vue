<script setup lang="ts">
defineProps<{
  title: string;
  description: string;
}>();
</script>

<template>
  <section class="f9-placeholder">
    <h1>{{ title }}</h1>
    <p>{{ description }}</p>
    <p class="f9-meta">该模块目录已按 C0-04 基线建立，后续任务将在其中实现具体能力。</p>
  </section>
</template>
