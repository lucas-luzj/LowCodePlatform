<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { ApiError, WorkflowTaskApiClient } from '../../shared/api-client';
import type { ApiClient, WorkflowTask, WorkflowTaskStatus } from '../../shared/api-client';

const props = withDefaults(
  defineProps<{
    appCode?: string | null;
    apiClient?: ApiClient | null;
    workflowTaskApiClient?: WorkflowTaskApiClient | null;
  }>(),
  { appCode: null, apiClient: null, workflowTaskApiClient: null },
);

const emit = defineEmits<{
  'task-updated': [payload: { action: string; taskId: string }];
}>();

type TasksLoadState = 'idle' | 'loading' | 'ready' | 'empty' | 'error' | 'unauthorized' | 'forbidden';
type TaskAction = 'claim' | 'complete' | 'reject' | 'transfer';

interface ErrorInfo {
  status: number;
  code: string;
  message: string;
  correlationId: string;
}

interface ActionFeedback extends ErrorInfo {
  kind: 'success' | 'error' | 'warning';
  action: TaskAction;
  taskId: string;
}

interface TaskInputField {
  name: string;
  type: string;
  required: boolean;
  options?: unknown[];
}

const STATUS_OPTIONS: ReadonlyArray<{ value: '' | WorkflowTaskStatus; label: string }> = [
  { value: '', label: '全部状态' },
  { value: 'Pending', label: 'Pending' },
  { value: 'Claimed', label: 'Claimed' },
  { value: 'Completed', label: 'Completed' },
  { value: 'Rejected', label: 'Rejected' },
  { value: 'Expired', label: 'Expired' },
  { value: 'Cancelled', label: 'Cancelled' },
];

const loadState = ref<TasksLoadState>('idle');
const tasks = ref<WorkflowTask[]>([]);
const statusFilter = ref<'' | WorkflowTaskStatus>('');
const loadError = ref<ErrorInfo | null>(null);
const feedback = ref<ActionFeedback | null>(null);
const busyAction = ref<string | null>(null);

const completeJson = ref<Record<string, string>>({});
const completeFields = ref<Record<string, Record<string, string>>>({});
const rejectReasons = ref<Record<string, string>>({});
const transferTargets = ref<Record<string, string>>({});

let loadToken = 0;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function resolveClient(): WorkflowTaskApiClient | null {
  if (props.workflowTaskApiClient) {
    return props.workflowTaskApiClient;
  }
  if (props.apiClient) {
    return new WorkflowTaskApiClient(props.apiClient);
  }
  return null;
}

function toErrorInfo(error: unknown): ErrorInfo {
  if (error instanceof ApiError) {
    return {
      status: error.status,
      code: error.code,
      message: error.message,
      correlationId: error.correlationId,
    };
  }
  const message = error instanceof Error ? error.message : String(error);
  return { status: 0, code: 'NETWORK_ERROR', message, correlationId: '' };
}

function formatActionError(action: TaskAction, info: ErrorInfo): string {
  const label =
    action === 'claim'
      ? '认领任务'
      : action === 'complete'
        ? '完成任务'
        : action === 'reject'
          ? '拒绝任务'
          : '转交任务';
  if (info.status === 401) {
    return `${label}失败（401 未认证）：${info.message || '请重新登录'}`;
  }
  if (info.status === 403) {
    return `${label}被服务端拒绝（403）：${info.message || '无权执行该操作'}`;
  }
  if (info.status === 404) {
    return `${label}失败（404）：${info.message || '任务不存在'}`;
  }
  if (info.status === 409) {
    return `${label}冲突（409）：${info.message || '任务状态已变化，请刷新后重试'}`;
  }
  if (info.status === 422) {
    return `${label}输入不合法（422）：${info.message || '请检查输入'}`;
  }
  if (info.status === 0) {
    return `${label}网络错误：${info.message || '请求失败'}`;
  }
  return `${label}失败：${info.message || '操作失败'}`;
}

async function load(): Promise<void> {
  const token = ++loadToken;
  const client = resolveClient();
  loadState.value = 'loading';
  loadError.value = null;
  if (!client) {
    loadState.value = 'error';
    loadError.value = {
      status: 0,
      code: 'CLIENT_MISSING',
      message: '未配置审批任务 API 客户端',
      correlationId: '',
    };
    return;
  }
  try {
    const result = await client.listTasks(statusFilter.value || undefined);
    if (token !== loadToken) {
      return;
    }
    tasks.value = result;
    loadState.value = result.length === 0 ? 'empty' : 'ready';
  } catch (error) {
    if (token !== loadToken) {
      return;
    }
    const info = toErrorInfo(error);
    loadError.value = info;
    tasks.value = [];
    if (info.status === 401) {
      loadState.value = 'unauthorized';
    } else if (info.status === 403) {
      loadState.value = 'forbidden';
    } else {
      loadState.value = 'error';
    }
  }
}

function setFilter(next: '' | WorkflowTaskStatus): Promise<void> {
  statusFilter.value = next;
  return load();
}

function onFilterChange(event: Event): void {
  const target = event.target as HTMLSelectElement | null;
  const value = target?.value ?? '';
  void setFilter(value as '' | WorkflowTaskStatus);
}

function readInputValue(event: Event): string {
  const target = event.target as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement | null;
  return target ? target.value : '';
}

function completeJsonValue(taskId: string): string {
  return completeJson.value[taskId] ?? '';
}

function completeFieldValue(taskId: string, fieldName: string): string {
  return completeFields.value[taskId]?.[fieldName] ?? '';
}

function rejectReasonValue(taskId: string): string {
  return rejectReasons.value[taskId] ?? '';
}

function transferTargetValue(taskId: string): string {
  return transferTargets.value[taskId] ?? '';
}

function setCompleteJson(taskId: string, value: string): void {
  completeJson.value = { ...completeJson.value, [taskId]: value };
}

function setCompleteField(taskId: string, fieldName: string, value: string): void {
  completeFields.value = {
    ...completeFields.value,
    [taskId]: { ...(completeFields.value[taskId] ?? {}), [fieldName]: value },
  };
}

function setRejectReason(taskId: string, value: string): void {
  rejectReasons.value = { ...rejectReasons.value, [taskId]: value };
}

function setTransferTarget(taskId: string, value: string): void {
  transferTargets.value = { ...transferTargets.value, [taskId]: value };
}

function taskInputFields(task: WorkflowTask): TaskInputField[] {
  const schema = task.input_schema;
  if (!isRecord(schema)) {
    return [];
  }
  const properties = schema['properties'];
  if (!isRecord(properties)) {
    return [];
  }
  const requiredRaw = schema['required'];
  const required = Array.isArray(requiredRaw)
    ? requiredRaw.filter((item): item is string => typeof item === 'string')
    : [];
  const fields: TaskInputField[] = [];
  for (const [name, definition] of Object.entries(properties)) {
    const defRecord = isRecord(definition) ? definition : {};
    const type = typeof defRecord['type'] === 'string' ? defRecord['type'] : 'string';
    const field: TaskInputField = { name, type, required: required.includes(name) };
    const enumValues = defRecord['enum'];
    if (Array.isArray(enumValues)) {
      field.options = enumValues;
    }
    fields.push(field);
  }
  return fields;
}

function requiredFieldNames(task: WorkflowTask): string[] {
  const schema = task.input_schema;
  if (!isRecord(schema)) {
    return [];
  }
  const required = schema['required'];
  return Array.isArray(required)
    ? required.filter((item): item is string => typeof item === 'string')
    : [];
}

type CompleteInputResult =
  | { ok: true; input: unknown }
  | { ok: false; message: string };

function buildCompleteInput(task: WorkflowTask): CompleteInputResult {
  const fields = taskInputFields(task);
  if (fields.length > 0) {
    const values = completeFields.value[task.id] ?? {};
    const input: Record<string, unknown> = {};
    for (const field of fields) {
      const raw = (values[field.name] ?? '').trim();
      if (raw.length === 0) {
        if (field.required) {
          return { ok: false, message: `字段 ${field.name} 为必填` };
        }
        continue;
      }
      if (field.type === 'integer') {
        const parsed = Number(raw);
        if (!Number.isInteger(parsed)) {
          return { ok: false, message: `字段 ${field.name} 必须为整数` };
        }
        input[field.name] = parsed;
        continue;
      }
      if (field.type === 'number' || field.type === 'decimal') {
        const parsed = Number(raw);
        if (!Number.isFinite(parsed)) {
          return { ok: false, message: `字段 ${field.name} 必须为数字` };
        }
        input[field.name] = parsed;
        continue;
      }
      if (field.type === 'boolean') {
        if (raw !== 'true' && raw !== 'false') {
          return { ok: false, message: `字段 ${field.name} 必须为 true/false` };
        }
        input[field.name] = raw === 'true';
        continue;
      }
      if (field.type === 'array' || field.type === 'object') {
        try {
          input[field.name] = JSON.parse(raw) as unknown;
        } catch {
          return { ok: false, message: `字段 ${field.name} 不是合法 JSON` };
        }
        continue;
      }
      input[field.name] = raw;
    }
    return { ok: true, input };
  }

  const raw = (completeJson.value[task.id] ?? '').trim();
  let input: unknown = {};
  if (raw.length > 0) {
    try {
      input = JSON.parse(raw) as unknown;
    } catch {
      return { ok: false, message: '完成输入必须为合法 JSON' };
    }
  }
  const required = requiredFieldNames(task);
  if (required.length > 0) {
    if (!isRecord(input)) {
      return { ok: false, message: '完成输入必须为 JSON 对象' };
    }
    for (const name of required) {
      if (!Object.prototype.hasOwnProperty.call(input, name) || input[name] === undefined || input[name] === null) {
        return { ok: false, message: `缺少必填字段 ${name}` };
      }
    }
  }
  return { ok: true, input };
}

function setValidationFeedback(taskId: string, action: TaskAction, message: string): void {
  feedback.value = {
    kind: 'warning',
    action,
    taskId,
    status: 0,
    code: 'VALIDATION_ERROR',
    message,
    correlationId: '',
  };
}

async function runAction(
  task: WorkflowTask,
  action: TaskAction,
  operation: (client: WorkflowTaskApiClient) => Promise<unknown>,
  successMessage: string,
): Promise<void> {
  const client = resolveClient();
  if (!client) {
    feedback.value = {
      kind: 'error',
      action,
      taskId: task.id,
      status: 0,
      code: 'CLIENT_MISSING',
      message: '未配置审批任务 API 客户端',
      correlationId: '',
    };
    return;
  }
  const busyKey = `${task.id}:${action}`;
  if (busyAction.value) {
    return;
  }
  busyAction.value = busyKey;
  feedback.value = null;
  try {
    await operation(client);
    feedback.value = {
      kind: 'success',
      action,
      taskId: task.id,
      status: 200,
      code: 'OK',
      message: successMessage,
      correlationId: '',
    };
    emit('task-updated', { action, taskId: task.id });
    await load();
  } catch (error) {
    const info = toErrorInfo(error);
    feedback.value = {
      kind: 'error',
      action,
      taskId: task.id,
      ...info,
      message: formatActionError(action, info),
    };
  } finally {
    busyAction.value = null;
  }
}

function claimTask(task: WorkflowTask): Promise<void> {
  return runAction(task, 'claim', (client) => client.claim(task.id), '任务已认领');
}

function completeTask(task: WorkflowTask): Promise<void> {
  const built = buildCompleteInput(task);
  if (!built.ok) {
    setValidationFeedback(task.id, 'complete', built.message);
    return Promise.resolve();
  }
  return runAction(
    task,
    'complete',
    (client) => client.complete(task.id, built.input),
    '任务已完成',
  );
}

function rejectTask(task: WorkflowTask): Promise<void> {
  const reason = (rejectReasons.value[task.id] ?? '').trim();
  if (reason.length === 0) {
    setValidationFeedback(task.id, 'reject', '请填写拒绝原因');
    return Promise.resolve();
  }
  return runAction(task, 'reject', (client) => client.reject(task.id, reason), '任务已拒绝');
}

function transferTask(task: WorkflowTask): Promise<void> {
  const target = (transferTargets.value[task.id] ?? '').trim();
  if (target.length === 0) {
    setValidationFeedback(task.id, 'transfer', '请填写转交目标主体 ID');
    return Promise.resolve();
  }
  return runAction(
    task,
    'transfer',
    (client) => client.transfer(task.id, target),
    '任务已转交',
  );
}

function isBusy(taskId: string, action: TaskAction): boolean {
  return busyAction.value === `${taskId}:${action}`;
}

onMounted(() => {
  void load();
});

defineExpose({
  load,
  refresh: load,
  setFilter,
  claimTask,
  completeTask,
  rejectTask,
  transferTask,
  getTasks: () => tasks.value,
  getState: () => loadState.value,
  getFilter: () => statusFilter.value,
  getError: () => loadError.value,
  getFeedback: () => feedback.value,
});
</script>

<template>
  <section
    class="f9-route f9-tasks"
    data-route="tasks"
    :data-app-code="appCode ?? ''"
    :data-state="loadState"
  >
    <header class="f9-tasks__bar">
      <div class="f9-tasks__title">
        <strong>审批任务</strong>
        <code v-if="appCode">{{ appCode }}</code>
      </div>
      <div class="f9-tasks__filters">
        <label for="f9-tasks-status-filter">状态筛选</label>
        <select
          id="f9-tasks-status-filter"
          data-testid="task-status-filter"
          :value="statusFilter"
          @change="onFilterChange"
        >
          <option v-for="option in STATUS_OPTIONS" :key="option.value" :value="option.value">
            {{ option.label }}
          </option>
        </select>
        <button type="button" data-action="refresh-tasks" @click="load">刷新</button>
      </div>
    </header>

    <p class="f9-tasks__hint" data-hint="authorization">
      按钮可用性仅作展示，不代替服务端授权；最终是否允许认领/完成/拒绝/转交由服务端裁决，403 将显示明确拒绝反馈。
    </p>

    <div
      v-if="loadState === 'loading' && tasks.length === 0"
      class="f9-tasks__state"
      data-testid="tasks-loading"
      role="status"
      aria-live="polite"
    >
      正在加载审批任务…
    </div>

    <div
      v-else-if="loadState === 'unauthorized' || loadState === 'forbidden' || loadState === 'error'"
      class="f9-tasks__state f9-tasks__state--error"
      data-testid="tasks-error-panel"
      role="alert"
      :data-error-status="loadError?.status ?? 0"
      :data-error-code="loadError?.code ?? ''"
      :data-correlation-id="loadError?.correlationId ?? ''"
    >
      <h2>
        <template v-if="loadState === 'forbidden'">无权访问审批任务（403）</template>
        <template v-else-if="loadState === 'unauthorized'">未认证或登录已失效（401）</template>
        <template v-else>审批任务加载失败</template>
      </h2>
      <p>{{ loadError?.message ?? '加载审批任务时发生错误。' }}</p>
      <p v-if="loadError?.code" class="f9-tasks__meta">错误码：<code>{{ loadError.code }}</code></p>
      <p v-if="loadError?.correlationId" class="f9-tasks__meta">
        追踪标识：{{ loadError.correlationId }}
      </p>
      <button type="button" data-action="retry-tasks" @click="load">重试</button>
    </div>

    <div
      v-else-if="loadState === 'empty' || tasks.length === 0"
      class="f9-tasks__state"
      data-testid="tasks-empty"
      role="status"
    >
      当前筛选条件下暂无审批任务。
    </div>

    <template v-else>
      <div
        v-if="feedback"
        class="f9-tasks__feedback"
        data-testid="tasks-feedback"
        role="status"
        :data-kind="feedback.kind"
        :data-action="feedback.action"
        :data-task-id="feedback.taskId"
        :data-status="feedback.status"
        :data-error-code="feedback.code"
        :data-correlation-id="feedback.correlationId"
      >
        <strong>{{ feedback.message }}</strong>
        <p v-if="feedback.code && feedback.kind !== 'success'" class="f9-tasks__meta">
          错误码：<code>{{ feedback.code }}</code>
        </p>
        <p v-if="feedback.correlationId" class="f9-tasks__meta">
          追踪标识：{{ feedback.correlationId }}
        </p>
      </div>

      <table class="f9-tasks__table">
        <thead>
          <tr>
            <th scope="col">标题</th>
            <th scope="col">实例</th>
            <th scope="col">步骤</th>
            <th scope="col">状态</th>
            <th scope="col">截止时间</th>
            <th scope="col">优先级</th>
            <th scope="col">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="task in tasks"
            :key="task.id"
            class="f9-tasks__row"
            data-testid="workflow-task-row"
            :data-task-id="task.id"
            :data-task-status="task.status"
          >
            <td data-column="title">
              <strong>{{ task.title }}</strong>
              <div class="f9-tasks__meta">{{ task.id }}</div>
            </td>
            <td data-column="instance_id"><code>{{ task.instance_id }}</code></td>
            <td data-column="step_id"><code>{{ task.step_id }}</code></td>
            <td data-column="status">
              <span class="f9-tasks__status" :data-status="task.status">{{ task.status }}</span>
            </td>
            <td data-column="due_at">{{ task.due_at ?? '—' }}</td>
            <td data-column="priority">{{ task.priority ?? 0 }}</td>
            <td data-column="actions" class="f9-tasks__actions">
              <div class="f9-tasks__action-group">
                <button
                  type="button"
                  data-action="claim"
                  :data-task-id="task.id"
                  :data-available="task.status === 'Pending' ? 'true' : 'false'"
                  :disabled="isBusy(task.id, 'claim')"
                  @click="claimTask(task)"
                >
                  认领
                </button>
              </div>

              <div class="f9-tasks__action-group" data-action-group="complete">
                <template v-if="taskInputFields(task).length > 0">
                  <input
                    v-for="field in taskInputFields(task)"
                    :key="field.name"
                    type="text"
                    :data-input-field="field.name"
                    :data-task-id="task.id"
                    :value="completeFieldValue(task.id, field.name)"
                    :placeholder="field.required ? `${field.name}（必填）` : field.name"
                    :aria-label="`完成任务字段 ${field.name}`"
                    @input="setCompleteField(task.id, field.name, readInputValue($event))"
                  />
                </template>
                <textarea
                  v-else
                  rows="2"
                  data-field="complete-input"
                  :data-task-id="task.id"
                  :value="completeJsonValue(task.id)"
                  placeholder='输入 JSON，例如 {"approved": true}'
                  aria-label="完成输入 JSON"
                  @input="setCompleteJson(task.id, readInputValue($event))"
                ></textarea>
                <button
                  type="button"
                  data-action="complete"
                  :data-task-id="task.id"
                  :disabled="isBusy(task.id, 'complete')"
                  @click="completeTask(task)"
                >
                  完成
                </button>
              </div>

              <div class="f9-tasks__action-group" data-action-group="reject">
                <input
                  type="text"
                  data-field="reject-reason"
                  :data-task-id="task.id"
                  :value="rejectReasonValue(task.id)"
                  placeholder="拒绝原因"
                  aria-label="拒绝原因"
                  @input="setRejectReason(task.id, readInputValue($event))"
                />
                <button
                  type="button"
                  data-action="reject"
                  :data-task-id="task.id"
                  :disabled="isBusy(task.id, 'reject')"
                  @click="rejectTask(task)"
                >
                  拒绝
                </button>
              </div>

              <div class="f9-tasks__action-group" data-action-group="transfer">
                <input
                  type="text"
                  data-field="transfer-target"
                  :data-task-id="task.id"
                  :value="transferTargetValue(task.id)"
                  placeholder="目标主体 ID"
                  aria-label="转交目标主体 ID"
                  @input="setTransferTarget(task.id, readInputValue($event))"
                />
                <button
                  type="button"
                  data-action="transfer"
                  :data-task-id="task.id"
                  :disabled="isBusy(task.id, 'transfer')"
                  @click="transferTask(task)"
                >
                  转交
                </button>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </template>
  </section>
</template>

<style scoped>
.f9-tasks {
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-md, 12px);
}

.f9-tasks__bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--f9-space-md, 12px);
  flex-wrap: wrap;
  padding: var(--f9-space-sm, 8px) var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: var(--f9-radius-md, 8px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-tasks__title,
.f9-tasks__filters {
  display: flex;
  align-items: center;
  gap: var(--f9-space-sm, 8px);
  flex-wrap: wrap;
}

.f9-tasks__hint {
  margin: 0;
  font-size: var(--f9-font-size-sm, 12px);
  color: var(--f9-color-text-secondary, #57606a);
}

.f9-tasks__state {
  padding: var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: var(--f9-radius-md, 8px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-tasks__state--error {
  border-color: var(--f9-color-danger, #dc2626);
  background: #fef2f2;
  color: #991b1b;
}

.f9-tasks__feedback {
  padding: var(--f9-space-sm, 8px) var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #d1d5db);
  border-radius: var(--f9-radius-sm, 6px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-tasks__feedback[data-kind='success'] {
  border-color: #1a7f37;
  background: #e6ffec;
}

.f9-tasks__feedback[data-kind='error'] {
  border-color: #cf222e;
  background: #ffebe9;
}

.f9-tasks__feedback[data-kind='warning'] {
  border-color: #9a6700;
  background: #fff8c5;
}

.f9-tasks__meta {
  color: var(--f9-color-text-secondary, #57606a);
  font-size: var(--f9-font-size-sm, 12px);
}

.f9-tasks__table {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
}

.f9-tasks__table th,
.f9-tasks__table td {
  padding: 8px;
  border-bottom: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  text-align: left;
  vertical-align: top;
}

.f9-tasks__status {
  display: inline-block;
  padding: 2px 8px;
  border-radius: 999px;
  background: var(--f9-color-primary-soft, #eef2ff);
  font-size: 12px;
}

.f9-tasks__actions {
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.f9-tasks__action-group {
  display: flex;
  gap: 6px;
  align-items: center;
  flex-wrap: wrap;
}

.f9-tasks__action-group input,
.f9-tasks__action-group textarea {
  min-width: 120px;
  padding: 4px 6px;
  border: 1px solid var(--f9-color-border-strong, #d1d5db);
  border-radius: 4px;
  font: inherit;
}
</style>
