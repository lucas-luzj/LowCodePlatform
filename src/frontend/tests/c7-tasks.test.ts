import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import {
  ApiError,
  WorkflowTaskApiClient,
  createApiClient,
} from '../src/shared/api-client';
import type { ApiClient, WorkflowTask } from '../src/shared/api-client';
import App from '../src/app-shell/App.vue';
import TasksRouteView from '../src/app-shell/views/TasksRouteView.vue';
import { navigate, resolveRoute } from '../src/app-shell/router';

interface MockResponseInit {
  status?: number;
  body?: unknown;
  headers?: Record<string, string>;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.body === undefined ? '' : JSON.stringify(init.body);
  const headerMap = new Map(
    Object.entries(init.headers ?? {}).map(([key, value]) => [key.toLowerCase(), value]),
  );
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: (name: string) => headerMap.get(name.toLowerCase()) ?? null },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

interface RecordedCall {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
  path: string;
  search: URLSearchParams;
}

interface RequestInfo {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
  path: string;
  search: URLSearchParams;
}

function makeTasksClient(
  handler: (request: RequestInfo) => Response | Promise<Response>,
): {
  calls: RecordedCall[];
  apiClient: ApiClient;
  taskClient: WorkflowTaskApiClient;
} {
  const calls: RecordedCall[] = [];
  const fetchImpl = vi.fn<typeof fetch>(async (input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url;
    const method = init?.method ?? 'GET';
    const headers = { ...((init?.headers ?? {}) as Record<string, string>) };
    const rawBody = typeof init?.body === 'string' ? init.body : undefined;
    const body = rawBody ? (JSON.parse(rawBody) as unknown) : undefined;
    const parsed = new URL(url);
    const request: RequestInfo = {
      url,
      method,
      headers,
      body,
      path: parsed.pathname,
      search: parsed.searchParams,
    };
    calls.push({ ...request });
    return handler(request);
  });
  const apiClient = createApiClient({
    baseUrl: 'https://api.form9.local',
    fetchImpl,
    getApiKey: () => 'task-key',
    getActiveDepartmentId: () => 'dept-9',
    generateCorrelationId: () => 'corr-tasks',
  });
  return { calls, apiClient, taskClient: new WorkflowTaskApiClient(apiClient) };
}

const TASK_PENDING: WorkflowTask = {
  id: '11111111-1111-4111-8111-111111111111',
  instance_id: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
  step_id: 'approve_order',
  title: '审批销售订单',
  description: '请确认订单金额',
  status: 'Pending',
  input_schema: {
    type: 'object',
    properties: {
      comment: { type: 'string' },
      approved: { type: 'boolean' },
    },
    required: ['approved'],
  },
  due_at: '2026-12-31T10:00:00Z',
  priority: 5,
};

const TASK_CLAIMED: WorkflowTask = {
  id: '22222222-2222-4222-8222-222222222222',
  instance_id: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  step_id: 'review_contract',
  title: '复核合同条款',
  status: 'Claimed',
  due_at: null,
  priority: 3,
};

describe('C7 WorkflowTaskApiClient 契约', () => {
  it('listTasks/claim/complete/reject/transfer 调用后端实际路径、方法与请求体', async () => {
    const backend = makeTasksClient((request) => {
      if (request.method === 'GET' && request.path === '/api/v1/runtime/workflow-tasks') {
        return mockResponse({ body: [TASK_PENDING] });
      }
      if (request.path.endsWith('/claim')) {
        return mockResponse({ body: { ...TASK_PENDING, status: 'Claimed' } });
      }
      if (request.path.endsWith('/complete')) {
        return mockResponse({ body: { id: TASK_PENDING.instance_id, status: 'Completed' } });
      }
      if (request.path.endsWith('/reject')) {
        return mockResponse({ body: { id: TASK_PENDING.instance_id, status: 'Rejected' } });
      }
      if (request.path.endsWith('/transfer')) {
        return mockResponse({ body: { ...TASK_PENDING, status: 'Pending', assignee_principal_id: 'u-2' } });
      }
      return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: 'unexpected' } });
    });

    const tasks = await backend.taskClient.listTasks();
    expect(tasks).toHaveLength(1);
    expect(tasks[0]?.title).toBe('审批销售订单');
    expect(backend.calls[0]?.url).toBe('https://api.form9.local/api/v1/runtime/workflow-tasks');
    expect(backend.calls[0]?.method).toBe('GET');
    expect(backend.calls[0]?.headers['X-Api-Key']).toBe('task-key');
    expect(backend.calls[0]?.headers['X-Active-Department-Id']).toBe('dept-9');
    expect(backend.calls[0]?.headers['X-Correlation-Id']).toBe('corr-tasks');

    await backend.taskClient.listTasks('Pending');
    expect(backend.calls[1]?.search.get('status')).toBe('Pending');

    await backend.taskClient.claim(TASK_PENDING.id);
    const claimCall = backend.calls[2];
    expect(claimCall?.method).toBe('POST');
    expect(claimCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/claim`);
    expect(claimCall?.body).toBeUndefined();

    await backend.taskClient.complete(TASK_PENDING.id, { approved: true, comment: '同意' });
    const completeCall = backend.calls[3];
    expect(completeCall?.method).toBe('POST');
    expect(completeCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/complete`);
    expect(completeCall?.body).toEqual({ input: { approved: true, comment: '同意' } });

    await backend.taskClient.reject(TASK_PENDING.id, '资料不全');
    const rejectCall = backend.calls[4];
    expect(rejectCall?.method).toBe('POST');
    expect(rejectCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/reject`);
    expect(rejectCall?.body).toEqual({ reason: '资料不全' });

    await backend.taskClient.transfer(TASK_PENDING.id, '33333333-3333-4333-8333-333333333333');
    const transferCall = backend.calls[5];
    expect(transferCall?.method).toBe('POST');
    expect(transferCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/transfer`);
    expect(transferCall?.body).toEqual({
      to_principal_id: '33333333-3333-4333-8333-333333333333',
    });
  });

  it('解析 401/403/404/409/422 错误信封并保留 code/status/correlation_id', async () => {
    const statuses = [401, 403, 404, 409, 422];
    for (const status of statuses) {
      const backend = makeTasksClient(() =>
        mockResponse({
          status,
          body: {
            code: `WORKFLOW_ERR_${status}`,
            message: `服务端错误 ${status}`,
            correlation_id: `corr-${status}`,
          },
        }),
      );
      await expect(backend.taskClient.claim(TASK_PENDING.id)).rejects.toMatchObject({
        name: 'ApiError',
        status,
        code: `WORKFLOW_ERR_${status}`,
        message: `服务端错误 ${status}`,
        correlationId: `corr-${status}`,
      });
    }
  });

  it('拒绝非法 taskId 且不发起网络请求', async () => {
    const backend = makeTasksClient(() => mockResponse({ body: [] }));
    await expect(backend.taskClient.claim('../bad/id')).rejects.toBeInstanceOf(ApiError);
    expect(backend.calls).toHaveLength(0);
  });
});

describe('C7 审批任务入口 TasksRouteView', () => {
  beforeEach(() => {
    navigate('/');
  });

  it('加载待办任务列表、展示字段并按状态筛选（携带服务端查询参数）', async () => {
    const backend = makeTasksClient((request) => {
      if (request.path !== '/api/v1/runtime/workflow-tasks') {
        return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: 'unexpected' } });
      }
      const status = request.search.get('status');
      const list = status === 'Pending' ? [TASK_PENDING] : [TASK_PENDING, TASK_CLAIMED];
      return mockResponse({ body: list });
    });
    const wrapper = mount(TasksRouteView, {
      props: { appCode: 'sales_demo', apiClient: backend.apiClient },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('[data-testid="tasks-loading"]').exists()).toBe(false);
    const rows = wrapper.findAll('[data-testid="workflow-task-row"]');
    expect(rows).toHaveLength(2);
    expect(rows[0]?.text()).toContain('审批销售订单');
    expect(rows[0]?.text()).toContain(TASK_PENDING.instance_id);
    expect(rows[0]?.text()).toContain(TASK_PENDING.step_id);
    expect(rows[0]?.text()).toContain('Pending');
    expect(rows[0]?.text()).toContain('2026-12-31T10:00:00Z');
    expect(rows[0]?.text()).toContain('5');
    expect(wrapper.text()).toContain('sales_demo');

    const firstCall = backend.calls[0];
    expect(firstCall?.method).toBe('GET');
    expect(firstCall?.url).toBe('https://api.form9.local/api/v1/runtime/workflow-tasks');
    expect(firstCall?.headers['X-Api-Key']).toBe('task-key');
    expect(firstCall?.headers['X-Correlation-Id']).toBe('corr-tasks');
    expect(firstCall?.headers['X-Active-Department-Id']).toBe('dept-9');

    await wrapper.find('[data-testid="task-status-filter"]').setValue('Pending');
    await flushPromises();
    await nextTick();
    const filterCall = backend.calls[backend.calls.length - 1];
    expect(filterCall?.method).toBe('GET');
    expect(filterCall?.search.get('status')).toBe('Pending');
    expect(wrapper.findAll('[data-testid="workflow-task-row"]')).toHaveLength(1);
    expect(wrapper.find('[data-testid="workflow-task-row"]').attributes('data-task-id')).toBe(TASK_PENDING.id);

    await wrapper.find('[data-testid="task-status-filter"]').setValue('');
    await flushPromises();
    expect(backend.calls[backend.calls.length - 1]?.search.get('status')).toBeNull();
    wrapper.unmount();
  });

  it('认领/完成/拒绝/转交调用正确 URL、方法与 body，成功后刷新列表', async () => {
    let listLoads = 0;
    const backend = makeTasksClient((request) => {
      if (request.method === 'GET' && request.path === '/api/v1/runtime/workflow-tasks') {
        listLoads += 1;
        return mockResponse({ body: [TASK_PENDING, TASK_CLAIMED] });
      }
      if (request.path === `/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/claim`) {
        return mockResponse({ body: { ...TASK_PENDING, status: 'Claimed' } });
      }
      if (request.path === `/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/complete`) {
        return mockResponse({ body: { id: TASK_PENDING.instance_id, status: 'Completed' } });
      }
      if (request.path === `/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/reject`) {
        return mockResponse({ body: { id: TASK_PENDING.instance_id, status: 'Rejected' } });
      }
      if (request.path === `/api/v1/runtime/workflow-tasks/${TASK_CLAIMED.id}/transfer`) {
        return mockResponse({ body: { ...TASK_CLAIMED, assignee_principal_id: 'u-2' } });
      }
      return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: `unexpected ${request.url}` } });
    });
    const wrapper = mount(TasksRouteView, {
      props: { workflowTaskApiClient: backend.taskClient },
    });
    await flushPromises();
    await nextTick();
    expect(listLoads).toBe(1);

    const pendingRow = () => wrapper.find(`[data-testid="workflow-task-row"][data-task-id="${TASK_PENDING.id}"]`);
    const claimedRow = () => wrapper.find(`[data-testid="workflow-task-row"][data-task-id="${TASK_CLAIMED.id}"]`);

    // 认领
    await pendingRow().find('[data-action="claim"]').trigger('click');
    await flushPromises();
    await nextTick();
    const claimCall = backend.calls.find((call) => call.path.endsWith('/claim'));
    expect(claimCall?.method).toBe('POST');
    expect(claimCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/claim`);
    expect(claimCall?.body).toBeUndefined();
    expect(wrapper.find('[data-testid="tasks-feedback"]').attributes('data-kind')).toBe('success');
    expect(wrapper.find('[data-testid="tasks-feedback"]').text()).toContain('任务已认领');
    expect(listLoads).toBe(2);

    // 表单字段驱动的完成（按 input_schema 校验）
    await pendingRow().find('[data-action="complete"]').trigger('click');
    await flushPromises();
    expect(backend.calls.some((call) => call.path.endsWith('/complete'))).toBe(false);
    const validationFeedback = wrapper.find('[data-testid="tasks-feedback"]');
    expect(validationFeedback.attributes('data-error-code')).toBe('VALIDATION_ERROR');
    expect(validationFeedback.text()).toContain('approved');

    await pendingRow().find('[data-input-field="comment"]').setValue('同意');
    await pendingRow().find('[data-input-field="approved"]').setValue('true');
    await pendingRow().find('[data-action="complete"]').trigger('click');
    await flushPromises();
    await nextTick();
    const completeCall = backend.calls.find((call) => call.path.endsWith('/complete'));
    expect(completeCall?.method).toBe('POST');
    expect(completeCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/complete`);
    expect(completeCall?.body).toEqual({ input: { comment: '同意', approved: true } });
    expect(wrapper.find('[data-testid="tasks-feedback"]').text()).toContain('任务已完成');
    expect(listLoads).toBe(3);

    // 拒绝（原因）
    await pendingRow().find('[data-field="reject-reason"]').setValue('资料不全');
    await pendingRow().find('[data-action="reject"]').trigger('click');
    await flushPromises();
    await nextTick();
    const rejectCall = backend.calls.find((call) => call.path.endsWith('/reject'));
    expect(rejectCall?.method).toBe('POST');
    expect(rejectCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_PENDING.id}/reject`);
    expect(rejectCall?.body).toEqual({ reason: '资料不全' });
    expect(wrapper.find('[data-testid="tasks-feedback"]').text()).toContain('任务已拒绝');
    expect(listLoads).toBe(4);

    // 转交（目标主体 id）
    await claimedRow().find('[data-field="transfer-target"]').setValue('33333333-3333-4333-8333-333333333333');
    await claimedRow().find('[data-action="transfer"]').trigger('click');
    await flushPromises();
    await nextTick();
    const transferCall = backend.calls.find((call) => call.path.endsWith('/transfer'));
    expect(transferCall?.method).toBe('POST');
    expect(transferCall?.path).toBe(`/api/v1/runtime/workflow-tasks/${TASK_CLAIMED.id}/transfer`);
    expect(transferCall?.body).toEqual({
      to_principal_id: '33333333-3333-4333-8333-333333333333',
    });
    expect(wrapper.find('[data-testid="tasks-feedback"]').text()).toContain('任务已转交');
    expect(listLoads).toBe(5);
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('无 input_schema 字段时支持 JSON 文本输入完成，并拒绝非法 JSON', async () => {
    const task: WorkflowTask = {
      id: '44444444-4444-4444-8444-444444444444',
      instance_id: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
      step_id: 'manual_check',
      title: '人工核对',
      status: 'Claimed',
    };
    const backend = makeTasksClient((request) => {
      if (request.method === 'GET') {
        return mockResponse({ body: [task] });
      }
      if (request.path.endsWith('/complete')) {
        return mockResponse({ body: { id: task.instance_id, status: 'Completed' } });
      }
      return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: 'unexpected' } });
    });
    const wrapper = mount(TasksRouteView, {
      props: { workflowTaskApiClient: backend.taskClient },
    });
    await flushPromises();
    await nextTick();
    const row = wrapper.find(`[data-testid="workflow-task-row"][data-task-id="${task.id}"]`);
    const textarea = row.find('[data-field="complete-input"]');
    expect(textarea.exists()).toBe(true);

    await textarea.setValue('{not-json');
    await row.find('[data-action="complete"]').trigger('click');
    await flushPromises();
    expect(backend.calls.some((call) => call.path.endsWith('/complete'))).toBe(false);
    expect(wrapper.find('[data-testid="tasks-feedback"]').attributes('data-error-code')).toBe(
      'VALIDATION_ERROR',
    );

    await textarea.setValue('{"note":"已人工核对"}');
    await row.find('[data-action="complete"]').trigger('click');
    await flushPromises();
    const completeCall = backend.calls.find((call) => call.path.endsWith('/complete'));
    expect(completeCall?.body).toEqual({ input: { note: '已人工核对' } });
    wrapper.unmount();
  });

  it('403/409/网络错误显示明确反馈；按钮可用性仅作展示不代替服务端拒绝', async () => {
    let claimAttempts = 0;
    const backend = makeTasksClient((request) => {
      if (request.method === 'GET') {
        return mockResponse({ body: [TASK_PENDING] });
      }
      if (request.path.endsWith('/claim')) {
        claimAttempts += 1;
        return mockResponse({
          status: 403,
          body: {
            code: 'WORKFLOW_FORBIDDEN',
            message: '当前用户不是该任务候选人',
            correlation_id: 'corr-403',
          },
        });
      }
      if (request.path.endsWith('/complete')) {
        return mockResponse({
          status: 409,
          body: {
            code: 'WORKFLOW_TASK_NOT_CLAIMABLE',
            message: '任务已被他人认领',
            correlation_id: 'corr-409',
          },
        });
      }
      if (request.path.endsWith('/reject')) {
        return Promise.reject(new TypeError('network down'));
      }
      return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: 'unexpected' } });
    });
    const wrapper = mount(TasksRouteView, {
      props: { workflowTaskApiClient: backend.taskClient },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('[data-hint="authorization"]').exists()).toBe(true);
    expect(wrapper.find('[data-hint="authorization"]').text()).toContain('不代替服务端授权');
    const row = wrapper.find('[data-testid="workflow-task-row"]');
    const claimButton = row.find('[data-action="claim"]');
    expect(claimButton.exists()).toBe(true);
    expect((claimButton.element as HTMLButtonElement).disabled).toBe(false);

    await claimButton.trigger('click');
    await flushPromises();
    await nextTick();
    expect(claimAttempts).toBe(1);
    const forbiddenFeedback = wrapper.find('[data-testid="tasks-feedback"]');
    expect(forbiddenFeedback.attributes('data-kind')).toBe('error');
    expect(forbiddenFeedback.attributes('data-status')).toBe('403');
    expect(forbiddenFeedback.attributes('data-error-code')).toBe('WORKFLOW_FORBIDDEN');
    expect(forbiddenFeedback.attributes('data-correlation-id')).toBe('corr-403');
    expect(forbiddenFeedback.text()).toContain('403');
    expect(forbiddenFeedback.text()).toContain('当前用户不是该任务候选人');
    expect(wrapper.findAll('[data-testid="workflow-task-row"]')).toHaveLength(1);

    await row.find('[data-action="complete"]').trigger('click');
    await flushPromises();
    await nextTick();
    // 缺少必填字段时先触发本地简单校验；补充字段后进入服务端 409
    await row.find('[data-input-field="approved"]').setValue('true');
    await row.find('[data-action="complete"]').trigger('click');
    await flushPromises();
    await nextTick();
    const conflictFeedback = wrapper.find('[data-testid="tasks-feedback"]');
    expect(conflictFeedback.attributes('data-status')).toBe('409');
    expect(conflictFeedback.attributes('data-error-code')).toBe('WORKFLOW_TASK_NOT_CLAIMABLE');
    expect(conflictFeedback.attributes('data-correlation-id')).toBe('corr-409');
    expect(conflictFeedback.text()).toContain('409');

    await row.find('[data-field="reject-reason"]').setValue('原因');
    await row.find('[data-action="reject"]').trigger('click');
    await flushPromises();
    await nextTick();
    const networkFeedback = wrapper.find('[data-testid="tasks-feedback"]');
    expect(networkFeedback.attributes('data-status')).toBe('0');
    expect(networkFeedback.attributes('data-error-code')).toBe('NETWORK_ERROR');
    expect(networkFeedback.text()).toContain('网络');
    expect(networkFeedback.attributes('data-correlation-id')).toBe('corr-tasks');
    wrapper.unmount();
  });

  it('列表加载 403 显示无权访问，加载中与空列表状态明确', async () => {
    const forbidden = makeTasksClient(() =>
      mockResponse({
        status: 403,
        body: { code: 'WORKFLOW_FORBIDDEN', message: '无权查看任务', correlation_id: 'corr-list-403' },
      }),
    );
    const forbiddenWrapper = mount(TasksRouteView, {
      props: { workflowTaskApiClient: forbidden.taskClient },
    });
    await flushPromises();
    await nextTick();
    expect(forbiddenWrapper.attributes('data-state')).toBe('forbidden');
    const panel = forbiddenWrapper.find('[data-testid="tasks-error-panel"]');
    expect(panel.text()).toContain('403');
    expect(panel.text()).toContain('无权查看任务');
    expect(panel.text()).toContain('corr-list-403');
    forbiddenWrapper.unmount();

    let resolveFetch: (response: Response) => void = () => undefined;
    const pending = new Promise<Response>((resolve) => {
      resolveFetch = resolve;
    });
    const fetchImpl = vi.fn<typeof fetch>(() => pending);
    const apiClient = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
    const loadingWrapper = mount(TasksRouteView, { props: { apiClient } });
    await nextTick();
    expect(loadingWrapper.attributes('data-state')).toBe('loading');
    expect(loadingWrapper.find('[data-testid="tasks-loading"]').text()).toContain('正在加载审批任务');
    resolveFetch(mockResponse({ body: [] }));
    await flushPromises();
    await nextTick();
    expect(loadingWrapper.attributes('data-state')).toBe('empty');
    expect(loadingWrapper.find('[data-testid="tasks-empty"]').text()).toContain('暂无审批任务');
    loadingWrapper.unmount();
  });

  it('hash 路由 #/tasks 与 #/tasks/{appCode} 解析并在 App 中渲染，首页与顶部导航含入口', async () => {
    expect(resolveRoute('/tasks').name).toBe('tasks');
    expect(resolveRoute('#/tasks/sales_demo').params).toEqual({ appCode: 'sales_demo' });
    expect(resolveRoute('/tasks/bad%20code').name).toBe('not_found');

    const backend = makeTasksClient((request) => {
      if (request.method === 'GET' && request.path === '/api/v1/runtime/workflow-tasks') {
        return mockResponse({ body: [TASK_PENDING] });
      }
      return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: 'unexpected' } });
    });

    navigate('/');
    const homeWrapper = mount(App, { props: { apiClient: backend.apiClient } });
    await nextTick();
    expect(homeWrapper.find('[data-home-link="tasks"]').attributes('href')).toBe('#/tasks');
    expect(homeWrapper.find('[data-nav="tasks"]').exists()).toBe(true);
    homeWrapper.unmount();

    navigate('/tasks');
    const wrapper = mount(App, { props: { apiClient: backend.apiClient } });
    await flushPromises();
    await nextTick();
    expect(wrapper.find('[data-route="tasks"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="workflow-task-row"]').text()).toContain('审批销售订单');
    expect(wrapper.find('[data-nav="tasks"]').classes()).toContain('active');
    wrapper.unmount();

    navigate('/tasks/sales_demo');
    const appScopeWrapper = mount(App, { props: { apiClient: backend.apiClient } });
    await flushPromises();
    await nextTick();
    const routeView = appScopeWrapper.find('[data-route="tasks"]');
    expect(routeView.attributes('data-app-code')).toBe('sales_demo');
    expect(routeView.text()).toContain('sales_demo');
    appScopeWrapper.unmount();
  });
});
