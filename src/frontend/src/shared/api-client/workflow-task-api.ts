import { ApiError, createApiClient } from './api-client';
import type { ApiCallOptions, ApiClient, ApiClientConfig } from './api-client';

/**
 * Workflow HumanTask 状态（与后端 WorkflowContractConstants 对齐）。
 * 前端仅按服务端返回值展示/筛选，不把状态判断当作授权边界。
 */
export const WORKFLOW_TASK_STATUSES = [
  'Pending',
  'Claimed',
  'Completed',
  'Rejected',
  'Cancelled',
  'Expired',
] as const;

export type WorkflowTaskStatus = (typeof WORKFLOW_TASK_STATUSES)[number];

export interface WorkflowTask {
  id: string;
  instance_id: string;
  step_id: string;
  title: string;
  description?: string | null;
  assignee_principal_id?: string | null;
  candidate_roles?: string[];
  candidate_departments?: string[];
  status: string;
  input_schema?: unknown;
  input?: unknown;
  result?: unknown;
  due_at?: string | null;
  priority?: number;
  created_at?: string;
  claimed_at?: string | null;
  claimed_by?: string | null;
  completed_at?: string | null;
  completed_by?: string | null;
}

export interface WorkflowInstanceDetail {
  id?: string;
  application_id?: string;
  workflow_id?: string;
  workflow_version?: number;
  business_key?: string | null;
  target_entity_id?: string | null;
  target_record_id?: string | null;
  status?: string;
  current_step_id?: string | null;
  context?: unknown;
  principal_id?: string | null;
  active_department_id?: string | null;
  correlation_id?: string;
  created_at?: string;
  updated_at?: string;
  completed_at?: string | null;
  [key: string]: unknown;
}

export interface WorkflowTaskApiClientConfig {
  apiClient?: ApiClient;
  baseUrl?: string;
  fetchImpl?: typeof fetch;
  defaultTimeoutMs?: number;
  apiKey?: string;
  getApiKey?: () => string | null | undefined | Promise<string | null | undefined>;
  getBearerToken?: () => string | null | undefined | Promise<string | null | undefined>;
  activeDepartmentId?: string;
  getActiveDepartmentId?: () => string | null | undefined | Promise<string | null | undefined>;
  generateCorrelationId?: () => string;
}

export type WorkflowTaskApiClientOptions = WorkflowTaskApiClientConfig | ApiClient;

const TASK_BASE_PATH = '/api/v1/runtime/workflow-tasks';
const TASK_ID_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_-]{0,149}$/;

function isApiClient(value: WorkflowTaskApiClientOptions): value is ApiClient {
  const candidate = value as Partial<ApiClient>;
  return (
    typeof candidate.request === 'function' &&
    typeof candidate.get === 'function' &&
    typeof candidate.put === 'function' &&
    typeof candidate.post === 'function'
  );
}

function invalidResponse(message: string, status = 200): ApiError {
  return new ApiError({
    code: 'INVALID_RESPONSE',
    message,
    status,
    correlationId: '',
  });
}

function assertTaskId(taskId: string): string {
  if (typeof taskId !== 'string' || !TASK_ID_PATTERN.test(taskId) || taskId.includes('..')) {
    throw new ApiError({
      code: 'INVALID_REQUEST',
      message: 'taskId 格式不合法',
      status: 0,
      correlationId: '',
    });
  }
  return encodeURIComponent(taskId);
}

function assertPrincipalId(toPrincipalId: string): string {
  if (typeof toPrincipalId !== 'string' || toPrincipalId.trim().length === 0 || toPrincipalId.includes('/')) {
    throw new ApiError({
      code: 'INVALID_REQUEST',
      message: 'to_principal_id 不能为空',
      status: 0,
      correlationId: '',
    });
  }
  return toPrincipalId.trim();
}

function parseTaskList(raw: unknown): WorkflowTask[] {
  if (!Array.isArray(raw)) {
    throw invalidResponse('工作流任务列表响应必须为数组');
  }
  const tasks: WorkflowTask[] = [];
  for (const [index, item] of raw.entries()) {
    if (typeof item !== 'object' || item === null || Array.isArray(item)) {
      throw invalidResponse(`工作流任务列表第 ${index} 项必须为对象`);
    }
    const record = item as Record<string, unknown>;
    const id = record['id'];
    if (typeof id !== 'string' || id.length === 0) {
      throw invalidResponse(`工作流任务列表第 ${index} 项缺少 id`);
    }
    tasks.push(record as unknown as WorkflowTask);
  }
  return tasks;
}

function parseTask(raw: unknown, label: string): WorkflowTask {
  if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
    throw invalidResponse(`${label}响应必须为对象`);
  }
  const record = raw as Record<string, unknown>;
  if (typeof record['id'] !== 'string' || record['id'].length === 0) {
    throw invalidResponse(`${label}响应缺少 id`);
  }
  return record as unknown as WorkflowTask;
}

/**
 * 审批 HumanTask API 客户端：复用共享 ApiClient 的认证头、X-Correlation-Id、
 * 部门上下文、超时与错误信封解析；不访问数据库，也不执行任何动态代码。
 */
export class WorkflowTaskApiClient {
  private readonly client: ApiClient;

  constructor(options: WorkflowTaskApiClientOptions) {
    if (isApiClient(options)) {
      this.client = options;
      return;
    }
    if (options.apiClient) {
      this.client = options.apiClient;
      return;
    }
    if (!options.baseUrl) {
      throw new Error('WorkflowTaskApiClient requires either an ApiClient or a baseUrl.');
    }
    const apiKey = options.apiKey;
    const activeDepartmentId = options.activeDepartmentId;
    const config: ApiClientConfig = {
      baseUrl: options.baseUrl,
      fetchImpl: options.fetchImpl,
      defaultTimeoutMs: options.defaultTimeoutMs,
      getBearerToken: options.getBearerToken,
      getApiKey: options.getApiKey ?? (apiKey !== undefined ? () => apiKey : undefined),
      getActiveDepartmentId:
        options.getActiveDepartmentId ??
        (activeDepartmentId !== undefined ? () => activeDepartmentId : undefined),
      generateCorrelationId: options.generateCorrelationId,
    };
    this.client = createApiClient(config);
  }

  async listTasks(
    status?: WorkflowTaskStatus | string | null,
    options: ApiCallOptions = {},
  ): Promise<WorkflowTask[]> {
    const query = status !== undefined && status !== null && status.trim().length > 0
      ? { status: status.trim() }
      : undefined;
    const raw = await this.client.get<unknown>(TASK_BASE_PATH, {
      ...options,
      ...(query ? { query } : {}),
    });
    return parseTaskList(raw);
  }

  async claim(taskId: string, options: ApiCallOptions = {}): Promise<WorkflowTask> {
    const raw = await this.client.post<unknown>(
      `${TASK_BASE_PATH}/${assertTaskId(taskId)}/claim`,
      undefined,
      options,
    );
    return parseTask(raw, '认领任务');
  }

  async complete(
    taskId: string,
    input?: unknown,
    options: ApiCallOptions = {},
  ): Promise<WorkflowInstanceDetail> {
    const raw = await this.client.post<unknown>(
      `${TASK_BASE_PATH}/${assertTaskId(taskId)}/complete`,
      { input: input === undefined ? null : input },
      options,
    );
    return parseInstanceDetail(raw, '完成任务');
  }

  async reject(
    taskId: string,
    reason?: string | null,
    options: ApiCallOptions = {},
  ): Promise<WorkflowInstanceDetail> {
    const raw = await this.client.post<unknown>(
      `${TASK_BASE_PATH}/${assertTaskId(taskId)}/reject`,
      { reason: reason === undefined ? null : reason },
      options,
    );
    return parseInstanceDetail(raw, '拒绝任务');
  }

  async transfer(
    taskId: string,
    toPrincipalId: string,
    options: ApiCallOptions = {},
  ): Promise<WorkflowTask> {
    const raw = await this.client.post<unknown>(
      `${TASK_BASE_PATH}/${assertTaskId(taskId)}/transfer`,
      { to_principal_id: assertPrincipalId(toPrincipalId) },
      options,
    );
    return parseTask(raw, '转交任务');
  }
}

function parseInstanceDetail(raw: unknown, label: string): WorkflowInstanceDetail {
  if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
    throw invalidResponse(`${label}响应必须为对象`);
  }
  return raw as WorkflowInstanceDetail;
}
