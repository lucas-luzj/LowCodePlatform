import { describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../src/shared/api-client';
import {
  InteractionRuntime,
  OperationApiAdapter,
} from '../src/ui-runtime/interaction-runtime';
import type {
  InteractionContext,
  NavigationHandler,
  PresentationHandler,
  PresentationState,
  PresentationUpdate,
  SelectionChange,
  SelectionHandler,
  InputHandler,
  InputChange,
  InteractionStatusChecker,
} from '../src/ui-runtime/interaction-runtime';

interface MockResponseInit {
  status?: number;
  body?: unknown;
  rawText?: string;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.rawText ?? (init.body === undefined ? '' : JSON.stringify(init.body));
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: () => null },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

const CONTEXT: InteractionContext = {
  page: { id: 'sales_order_list' },
  record: {
    id: '11111111-1111-4111-8111-111111111111',
    order_no: 'SO-001',
    status: 'draft',
    version: 2,
  },
  selection: { ids: ['1', '2'], primary: { id: '11111111-1111-4111-8111-111111111111', version: 2 } },
  form: { total_amount: 150, enabled: true },
  user: { id: 'u-1' },
  department: { id: 'd-1' },
};

function succeededBody(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    execution_id: '22222222-2222-4222-8222-222222222222',
    status: 'Succeeded',
    operation_id: 'submit_sales_order',
    operation_version: 1,
    output: { ok: true },
    idempotency_replayed: false,
    correlation_id: 'corr-ok',
    ...overrides,
  };
}

function commandInteraction(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    interaction_id: 'submit_order',
    description: '提交销售订单',
    trigger: { type: 'click', source_node_id: 'submit_order_button' },
    input_mapping: [
      { target: 'order_id', source: 'context', path: 'record.id' },
      { target: 'expected_version', source: 'context', path: 'record.version' },
    ],
    action: {
      type: 'command',
      command: {
        operation_id: 'submit_sales_order',
        operation_version: 1,
        idempotency: { mode: 'auto', required: true },
        timeout_ms: 30000,
      },
    },
    result_handling: {
      succeeded: {
        feedback: { success: { message: '订单已提交', tone: 'success' } },
        refresh_bindings: ['orders_binding'],
        close_dialog: true,
      },
      rejected: {
        message: '业务条件不满足，订单未提交',
      },
      failed: {
        feedback: { error: { message: '提交失败，请稍后重试', tone: 'error' } },
      },
      outcome_unknown: {
        message: '提交结果待确认，请先确认结果再继续',
        feedback: { warning: { message: '提交结果待确认，请先确认结果再继续', tone: 'warning' } },
      },
      in_progress: {
        message: '正在处理中，请稍候',
        feedback: { loading: { message: '正在处理中，请稍候' } },
      },
    },
    feedback: {
      loading: { message: '正在提交订单...' },
    },
    error_handling: [
      { error_code: 'OPERATION_FORBIDDEN', mode: 'dialog', message: '无权执行该操作' },
      { error_code: 'OPERATION_CONCURRENCY_CONFLICT', mode: 'dialog', message: '订单已被其他人修改，请刷新后重试' },
    ],
    permission_requirements: [
      { capability: 'sales_order.submit', resource: 'sales_order', description: '仅展示提示' },
    ],
    ...overrides,
  };
}

interface HarnessOptions {
  fetchImpl?: typeof fetch;
  navigation?: NavigationHandler;
  selection?: SelectionHandler;
  input?: InputHandler;
  presentation?: PresentationHandler;
  statusChecker?: InteractionStatusChecker;
}

function makeHarness(options: HarnessOptions = {}): {
  fetchImpl: ReturnType<typeof vi.fn<typeof fetch>>;
  runtime: InteractionRuntime;
} {
  const fetchImpl =
    options.fetchImpl !== undefined
      ? (options.fetchImpl as unknown as ReturnType<typeof vi.fn<typeof fetch>>)
      : vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: succeededBody() }));
  const client = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
  const adapter = new OperationApiAdapter({ client, applicationCode: 'sales_demo' });
  const runtime = new InteractionRuntime({
    adapter,
    navigation: options.navigation,
    selection: options.selection,
    input: options.input,
    presentation: options.presentation,
    statusChecker: options.statusChecker,
  });
  return { fetchImpl, runtime };
}

function parseBody(call: unknown[] | undefined): Record<string, unknown> {
  const init = call?.[1] as RequestInit | undefined;
  return JSON.parse(String(init?.body)) as Record<string, unknown>;
}

describe('InteractionRuntime Command 与结果反馈', () => {
  it('Command 调用正式 Operation API 并携带映射输入、幂等键与 If-Match', async () => {
    const navigate = vi.fn();
    const { fetchImpl, runtime } = makeHarness({
      navigation: { allowed_page_ids: ['sales_order_detail'], navigate },
    });
    const interaction = commandInteraction({
      result_handling: {
        succeeded: {
          feedback: { success: { message: '订单已提交', tone: 'success' } },
          refresh_bindings: ['orders_binding'],
          close_dialog: true,
          navigation: {
            type: 'navigation',
            target: {
              mode: 'push',
              page_id: 'sales_order_detail',
              params: { order_id: { source: 'context', path: 'record.id' } },
            },
          },
        },
      },
    });
    const result = await runtime.invoke(interaction, CONTEXT);
    expect(result.status).toBe('succeeded');
    expect(result.feedback?.kind).toBe('success');
    expect(result.feedback?.message).toBe('订单已提交');
    expect(result.refresh_bindings).toEqual(['orders_binding']);
    expect(result.close_dialog).toBe(true);
    expect(result.navigation).toMatchObject({
      mode: 'push',
      page_id: 'sales_order_detail',
      params: { order_id: CONTEXT.record?.id },
    });
    expect(navigate).toHaveBeenCalledTimes(1);

    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(String(url)).toBe(
      'https://api.form9.local/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute',
    );
    const headers = init?.headers as Record<string, string>;
    expect(headers['If-Match']).toBe('"2"');
    const body = parseBody(fetchImpl.mock.calls[0]);
    expect(body).toEqual({
      operation_version: 1,
      input: { order_id: CONTEXT.record?.id },
      expected_version: 2,
      idempotency_key: result.idempotency_key,
    });
  });

  it('重复点击在途去重只发一次请求；成功后缓存复用同一幂等键且不重复提交', async () => {
    let resolveFetch: ((value: Response) => void) | undefined;
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation(
      () =>
        new Promise<Response>((resolve) => {
          resolveFetch = resolve;
        }),
    );
    const { runtime } = makeHarness({ fetchImpl });
    const interaction = commandInteraction();
    const first = runtime.invoke(interaction, CONTEXT);
    const second = runtime.invoke(interaction, CONTEXT);
    for (let i = 0; i < 10 && !resolveFetch; i += 1) {
      await Promise.resolve();
    }
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    resolveFetch?.(mockResponse({ body: succeededBody() }));
    const [result1, result2] = await Promise.all([first, second]);
    expect(result1.status).toBe('succeeded');
    expect(result2.status).toBe('succeeded');
    expect(result2.deduplicated).toBe(true);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    expect(result1.idempotency_key).toBe(result2.idempotency_key);

    const third = await runtime.invoke(interaction, CONTEXT);
    expect(third.status).toBe('succeeded');
    expect(third.deduplicated).toBe(true);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const key = parseBody(fetchImpl.mock.calls[0]).idempotency_key;
    expect(third.idempotency_key).toBe(key);
  });

  it('Failed 显示可恢复反馈与 correlation_id；重试复用同一幂等键', async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(
        mockResponse({
          status: 500,
          body: { code: 'OPERATION_FAILED', message: '内部错误', correlation_id: 'corr-500' },
        }),
      )
      .mockResolvedValueOnce(mockResponse({ body: succeededBody({ correlation_id: 'corr-retry-ok' }) }));
    const { runtime } = makeHarness({ fetchImpl });
    const interaction = commandInteraction();
    const failed = await runtime.invoke(interaction, CONTEXT);
    expect(failed.status).toBe('failed');
    expect(failed.feedback?.kind).toBe('error');
    expect(failed.feedback?.recoverable).toBe(true);
    expect(failed.feedback?.correlation_id).toBe('corr-500');
    expect(failed.correlation_id).toBe('corr-500');
    expect(failed.error_code).toBe('OPERATION_FAILED');

    const retried = await runtime.invoke(interaction, CONTEXT);
    expect(retried.status).toBe('succeeded');
    expect(fetchImpl).toHaveBeenCalledTimes(2);
    const key1 = parseBody(fetchImpl.mock.calls[0]).idempotency_key;
    const key2 = parseBody(fetchImpl.mock.calls[1]).idempotency_key;
    expect(key2).toBe(key1);
  });

  it('Rejected 显示业务原因而不是系统崩溃，支持 error_handling 映射', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          status: 'Rejected',
          operation_id: 'submit_sales_order',
          operation_version: 1,
          error: { code: 'OPERATION_PRECONDITION_FAILED', message: '订单状态不允许提交' },
          correlation_id: 'corr-rej',
        },
      }),
    );
    const { runtime } = makeHarness({ fetchImpl });
    const plain = commandInteraction({ error_handling: [] });
    const result = await runtime.invoke(plain, CONTEXT);
    expect(result.status).toBe('rejected');
    expect(result.feedback?.kind).toBe('warning');
    expect(result.feedback?.message).toContain('订单状态不允许提交');
    expect(result.feedback?.recoverable).not.toBe(true);
    expect(result.correlation_id).toBe('corr-rej');

    const mapped = commandInteraction({
      error_handling: [
        { error_code: 'OPERATION_PRECONDITION_FAILED', mode: 'toast', message: '订单当前状态不可提交，请刷新' },
      ],
    });
    const mappedResult = await runtime.invoke(mapped, CONTEXT);
    expect(mappedResult.status).toBe('rejected');
    expect(mappedResult.feedback?.message).toBe('订单当前状态不可提交，请刷新');
    expect(mappedResult.feedback?.mode).toBe('toast');
  });

  it('OutcomeUnknown 不自动再次提交，通过 reconcile 确认结果', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('network down'));
    const statusChecker = vi.fn<InteractionStatusChecker>().mockResolvedValue({
      status: 'Succeeded',
      output: { order_status: 'submitted' },
      correlation_id: 'corr-ok',
    });
    const { runtime } = makeHarness({ fetchImpl, statusChecker });
    const interaction = commandInteraction();
    const first = await runtime.invoke(interaction, CONTEXT);
    expect(first.status).toBe('outcome_unknown');
    expect(first.feedback?.kind).toBe('warning');
    expect(first.feedback?.message).toContain('结果待确认');
    expect(first.reconcile_available).toBe(true);
    expect(fetchImpl).toHaveBeenCalledTimes(1);

    const repeated = await runtime.invoke(interaction, CONTEXT);
    expect(repeated.status).toBe('outcome_unknown');
    expect(repeated.deduplicated).toBe(true);
    expect(fetchImpl).toHaveBeenCalledTimes(1);

    const reconciled = await runtime.reconcile(interaction, CONTEXT);
    expect(statusChecker).toHaveBeenCalledTimes(1);
    const request = statusChecker.mock.calls[0]?.[0];
    expect(request?.interaction_id).toBe('submit_order');
    expect(request?.operation_id).toBe('submit_sales_order');
    expect(request?.idempotency_key).toBe(first.idempotency_key);
    expect(request?.correlation_id).toBe(first.correlation_id);
    expect(reconciled.status).toBe('succeeded');
    expect(reconciled.feedback?.message).toBe('订单已提交');
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('未配置 statusChecker 时 reconcile 明确返回待确认提示，不重新提交', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('network down'));
    const { runtime } = makeHarness({ fetchImpl });
    const interaction = commandInteraction();
    const first = await runtime.invoke(interaction, CONTEXT);
    expect(first.status).toBe('outcome_unknown');
    const reconciled = await runtime.reconcile(interaction, CONTEXT);
    expect(reconciled.status).toBe('outcome_unknown');
    expect(reconciled.error_code).toBe('RECONCILE_UNAVAILABLE');
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('InProgress 返回处理中状态并支持确认', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          status: 'InProgress',
          operation_id: 'submit_sales_order',
          operation_version: 1,
          error: { code: 'OPERATION_IDEMPOTENCY_IN_PROGRESS', message: '处理中' },
          correlation_id: 'corr-prog',
        },
      }),
    );
    const statusChecker = vi.fn<InteractionStatusChecker>().mockResolvedValue({
      status: 'Succeeded',
      correlation_id: 'corr-prog',
    });
    const { runtime } = makeHarness({ fetchImpl, statusChecker });
    const interaction = commandInteraction();
    const result = await runtime.invoke(interaction, CONTEXT);
    expect(result.status).toBe('in_progress');
    expect(result.feedback?.kind).toBe('info');
    expect(result.feedback?.message).toBe('正在处理中，请稍候');
    expect(result.reconcile_available).toBe(true);
    const repeated = await runtime.invoke(interaction, CONTEXT);
    expect(repeated.deduplicated).toBe(true);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const reconciled = await runtime.reconcile(interaction, CONTEXT);
    expect(reconciled.status).toBe('succeeded');
  });

  it('服务端 403 显示拒绝反馈；permission_requirements 不阻止也不代替服务端授权', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 403,
        body: {
          code: 'OPERATION_FORBIDDEN',
          message: 'The principal is not authorized to execute this operation.',
          correlation_id: 'corr-403',
        },
      }),
    );
    const { runtime } = makeHarness({ fetchImpl });
    const interaction = commandInteraction({
      permission_requirements: [{ capability: 'sales_order.submit', resource: 'sales_order' }],
      error_handling: [],
    });
    const result = await runtime.invoke(interaction, { ...CONTEXT, user: {} });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    expect(result.status).toBe('failed');
    expect(result.feedback?.kind).toBe('error');
    expect(result.feedback?.message).toBe('无权执行该操作');
    expect(result.error_code).toBe('OPERATION_FORBIDDEN');
    expect(result.correlation_id).toBe('corr-403');
  });

  it('provided 幂等键来自白名单上下文；缺失时拒绝且不发请求', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: succeededBody() }));
    const { runtime } = makeHarness({ fetchImpl });
    const interaction = commandInteraction({
      input_mapping: [{ target: 'order_id', source: 'context', path: 'record.id' }],
      action: {
        type: 'command',
        command: {
          operation_id: 'submit_sales_order',
          operation_version: 1,
          idempotency: { mode: 'provided', key_path: 'form.idempotency_key', required: true },
        },
      },
    });
    const ok = await runtime.invoke(interaction, { ...CONTEXT, form: { idempotency_key: 'client-key-9' } });
    expect(ok.status).toBe('succeeded');
    expect(parseBody(fetchImpl.mock.calls[0]).idempotency_key).toBe('client-key-9');

    const missing = await runtime.invoke(interaction, { ...CONTEXT, form: {} });
    expect(missing.status).toBe('invalid');
    expect(missing.error_code).toBe('MISSING_IDEMPOTENCY_KEY');
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('条件不满足或触发器不匹配时跳过，未知动作拒绝且不发请求', async () => {
    const { fetchImpl, runtime } = makeHarness();
    const skipped = await runtime.invoke(
      commandInteraction({
        condition: {
          operator: 'eq',
          arguments: [
            { kind: 'context', path: 'record.status' },
            { kind: 'literal', value: 'submitted' },
          ],
        },
      }),
      CONTEXT,
    );
    expect(skipped.status).toBe('skipped');

    const mismatch = await runtime.invoke(commandInteraction(), CONTEXT, { trigger_type: 'submit' });
    expect(mismatch.status).toBe('skipped');

    const unknown = await runtime.invoke(
      {
        interaction_id: 'run_script',
        trigger: { type: 'click' },
        action: { type: 'run_script', script: 'alert(1)' },
      },
      CONTEXT,
    );
    expect(unknown.status).toBe('invalid');
    expect(unknown.diagnostics?.map((item) => item.code)).toEqual(
      expect.arrayContaining(['UNKNOWN_ACTION_TYPE', 'FORBIDDEN_FIELD']),
    );
    expect(fetchImpl).not.toHaveBeenCalled();
  });
});

describe('InteractionRuntime 受控动作', () => {
  it('Navigation 仅允许已注册页面/路由白名单回调', async () => {
    const navigate = vi.fn();
    const { runtime } = makeHarness({
      navigation: {
        allowed_page_ids: ['sales_order_detail'],
        allowed_route_paths: ['/sales-order/:id'],
        navigate,
      },
    });
    const navigationInteraction: Record<string, unknown> = {
      interaction_id: 'open_detail',
      trigger: { type: 'row_action' },
      action: {
        type: 'navigation',
        target: {
          mode: 'push',
          page_id: 'sales_order_detail',
          params: { order_id: { source: 'context', path: 'selection.primary.id' } },
        },
      },
    };
    const ok = await runtime.invoke(navigationInteraction, CONTEXT);
    expect(ok.status).toBe('succeeded');
    expect(ok.navigation).toEqual({
      mode: 'push',
      page_id: 'sales_order_detail',
      params: { order_id: '11111111-1111-4111-8111-111111111111' },
    });
    expect(navigate).toHaveBeenCalledWith({
      mode: 'push',
      page_id: 'sales_order_detail',
      params: { order_id: '11111111-1111-4111-8111-111111111111' },
    });

    const blocked = await runtime.invoke(
      {
        interaction_id: 'open_secret',
        trigger: { type: 'click' },
        action: { type: 'navigation', target: { mode: 'push', page_id: 'secret_page' } },
      },
      CONTEXT,
    );
    expect(blocked.status).toBe('failed');
    expect(blocked.error_code).toBe('NAVIGATION_TARGET_NOT_ALLOWED');
    expect(navigate).toHaveBeenCalledTimes(1);

    const routeOk = await runtime.invoke(
      {
        interaction_id: 'open_route',
        trigger: { type: 'click' },
        action: { type: 'navigation', target: { mode: 'replace', route_path: '/sales-order/:id' } },
      },
      CONTEXT,
    );
    expect(routeOk.status).toBe('succeeded');
    expect(navigate).toHaveBeenCalledTimes(2);
  });

  it('未注册导航回调时拒绝导航', async () => {
    const { runtime } = makeHarness();
    const result = await runtime.invoke(
      {
        interaction_id: 'open_detail',
        trigger: { type: 'click' },
        action: { type: 'navigation', target: { mode: 'push', page_id: 'sales_order_detail' } },
      },
      CONTEXT,
    );
    expect(result.status).toBe('failed');
    expect(result.error_code).toBe('NAVIGATION_HANDLER_MISSING');
  });

  it('Selection/Presentation/Input/Composition 顺序执行且只更新 UI 状态', async () => {
    const selectionHandler = vi.fn<SelectionHandler['update']>();
    const presentationUpdates: PresentationUpdate[] = [];
    const presentationHandler: PresentationHandler = {
      apply: (update: PresentationUpdate, state: PresentationState) => {
        presentationUpdates.push(update);
        expect(state.toast ?? state.alert ?? state.dialog).not.toBeNull();
      },
    };
    const inputHandler = vi.fn<InputHandler['apply']>();
    const { fetchImpl, runtime } = makeHarness({
      selection: { update: selectionHandler },
      input: { apply: inputHandler },
      presentation: presentationHandler,
    });
    const interaction = {
      interaction_id: 'ui_composition',
      trigger: { type: 'click' },
      action: {
        type: 'composition',
        steps: [
          { type: 'selection', operation: 'set', target: 'selected', path: 'selection.ids' },
          { type: 'presentation', operation: 'show_toast', message: '已选择', tone: 'info' },
          { type: 'presentation', operation: 'show_alert', message: '请注意', tone: 'warning' },
          { type: 'selection', operation: 'set', target: 'flag', path: 'form.enabled' },
          { type: 'selection', operation: 'toggle', target: 'flag' },
          { type: 'input', operation: 'set_value', target: 'order_no', path: 'record.order_no' },
          { type: 'presentation', operation: 'refresh_view', target: 'orders_binding' },
        ],
      },
    };
    const result = await runtime.invoke(interaction, CONTEXT);
    expect(result.status).toBe('succeeded');
    expect(fetchImpl).not.toHaveBeenCalled();
    expect(result.selection).toEqual({
      operation: 'toggle',
      target: 'flag',
      value: false,
      previous: true,
    });
    expect(result.input_change).toEqual({
      operation: 'set_value',
      target: 'order_no',
      value: 'SO-001',
      previous: undefined,
    });
    expect(runtime.getSelectionState('selected')).toEqual(['1', '2']);
    expect(runtime.getSelectionState('flag')).toBe(false);
    expect(runtime.getInputState('order_no')).toBe('SO-001');
    expect(presentationUpdates.map((item) => item.operation)).toEqual([
      'show_toast',
      'show_alert',
      'refresh_view',
    ]);
    const state = runtime.getPresentationState();
    expect(state.toast).toMatchObject({ message: '已选择', tone: 'info' });
    expect(state.alert).toMatchObject({ message: '请注意', tone: 'warning' });
    expect(state.refreshed).toContain('orders_binding');
    expect(selectionHandler).toHaveBeenCalledTimes(3);
    expect(inputHandler).toHaveBeenCalledTimes(1);
    const change = selectionHandler.mock.calls[0]?.[0] as SelectionChange;
    expect(change.target).toBe('selected');
    expect(change.value).toEqual(['1', '2']);
    const inputChange = inputHandler.mock.calls[0]?.[0] as InputChange;
    expect(inputChange.value).toBe('SO-001');
  });

  it('Composition 中 Command 失败后停止后续步骤', async () => {
    const toast = vi.fn();
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ status: 500, body: { code: 'OPERATION_FAILED', message: '失败', correlation_id: 'c-500' } }),
    );
    const { runtime } = makeHarness({ fetchImpl, presentation: { apply: toast } });
    const interaction = commandInteraction({
      action: {
        type: 'composition',
        steps: [
          {
            type: 'command',
            command: { operation_id: 'submit_sales_order', operation_version: 1 },
          },
          { type: 'presentation', operation: 'show_toast', message: '不应出现' },
        ],
      },
    });
    const result = await runtime.invoke(interaction, CONTEXT);
    expect(result.status).toBe('failed');
    expect(toast).not.toHaveBeenCalled();
    expect(runtime.getPresentationState().toast).toBeNull();
  });
});
