import { flushPromises, mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../src/shared/api-client';
import {
  InteractionHost,
  InteractionRuntime,
  OperationApiAdapter,
  useInteraction,
} from '../src/ui-runtime/interaction-runtime';
import type {
  InteractionContext,
  InteractionStatusChecker,
} from '../src/ui-runtime/interaction-runtime';

interface MockResponseInit {
  status?: number;
  body?: unknown;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.body === undefined ? '' : JSON.stringify(init.body);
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
  record: { id: '11111111-1111-4111-8111-111111111111', status: 'draft', version: 2 },
  selection: { ids: ['1'], primary: { id: '11111111-1111-4111-8111-111111111111', version: 2 } },
  form: { total_amount: 150 },
  user: { id: 'u-1' },
  department: { id: 'd-1' },
};

function succeededBody(): Record<string, unknown> {
  return {
    execution_id: '22222222-2222-4222-8222-222222222222',
    status: 'Succeeded',
    operation_id: 'submit_sales_order',
    operation_version: 1,
    output: { ok: true },
    idempotency_replayed: false,
    correlation_id: 'corr-ok',
  };
}

function commandInteraction(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    interaction_id: 'submit_order',
    description: '提交销售订单',
    trigger: { type: 'click' },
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
      },
    },
    result_handling: {
      succeeded: { feedback: { success: { message: '订单已提交', tone: 'success' } } },
      rejected: { message: '业务条件不满足，订单未提交' },
      failed: { feedback: { error: { message: '提交失败，请稍后重试', tone: 'error' } } },
      outcome_unknown: {
        message: '提交结果待确认，请先确认结果再继续',
        feedback: { warning: { message: '提交结果待确认，请先确认结果再继续', tone: 'warning' } },
      },
      in_progress: {
        message: '正在处理中，请稍候',
        feedback: { loading: { message: '正在处理中，请稍候' } },
      },
    },
    feedback: { loading: { message: '正在提交订单...' } },
    ...overrides,
  };
}

function makeRuntime(
  fetchImpl: typeof fetch,
  statusChecker?: InteractionStatusChecker,
): InteractionRuntime {
  const client = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
  const adapter = new OperationApiAdapter({ client, applicationCode: 'sales_demo' });
  return new InteractionRuntime({ adapter, statusChecker });
}

afterEach(() => {
  vi.useRealTimers();
});

describe('useInteraction composable', () => {
  it('确认反馈流程：trigger 进入 confirming，confirm 才调用 Operation，cancel 取消', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: succeededBody() }));
    const runtime = makeRuntime(fetchImpl);
    const interaction = commandInteraction({
      feedback: {
        confirm: { title: '提交订单', message: '确认提交？', confirm_label: '确认', cancel_label: '取消' },
        loading: { message: '正在提交订单...' },
      },
    });
    const controller = useInteraction({ runtime, interaction, context: CONTEXT });
    const pending = await controller.trigger();
    expect(pending).toBeNull();
    expect(controller.status.value).toBe('confirming');
    expect(controller.confirmMessage.value?.message).toBe('确认提交？');
    expect(fetchImpl).not.toHaveBeenCalled();

    const result = await controller.confirm();
    expect(result?.status).toBe('succeeded');
    expect(controller.status.value).toBe('succeeded');
    expect(fetchImpl).toHaveBeenCalledTimes(1);

    controller.reset();
    await controller.trigger();
    expect(controller.status.value).toBe('confirming');
    controller.cancel();
    expect(controller.status.value).toBe('idle');
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('加载态与 InProgress 状态，轮询通过 reconcile 而非再次提交', async () => {
    let resolveFetch: ((value: Response) => void) | undefined;
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation(
      () =>
        new Promise<Response>((resolve) => {
          resolveFetch = resolve;
        }),
    );
    const runtime = makeRuntime(fetchImpl);
    const controller = useInteraction({ runtime, interaction: commandInteraction(), context: CONTEXT });
    const pending = controller.trigger();
    expect(controller.status.value).toBe('loading');
    expect(controller.loading.value).toBe(true);
    for (let i = 0; i < 10 && !resolveFetch; i += 1) {
      await Promise.resolve();
    }
    resolveFetch?.(mockResponse({ body: succeededBody() }));
    await pending;
    expect(controller.status.value).toBe('succeeded');
    expect(controller.loading.value).toBe(false);

    const inProgressFetch = vi.fn<typeof fetch>().mockResolvedValue(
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
    const statusChecker = vi
      .fn<InteractionStatusChecker>()
      .mockResolvedValueOnce({ status: 'InProgress', correlation_id: 'corr-prog' })
      .mockResolvedValueOnce({ status: 'Succeeded', correlation_id: 'corr-prog' });
    const pollRuntime = makeRuntime(inProgressFetch, statusChecker);
    vi.useFakeTimers();
    const pollController = useInteraction({
      runtime: pollRuntime,
      interaction: commandInteraction(),
      context: CONTEXT,
      pollIntervalMs: 10,
      maxPollAttempts: 3,
    });
    await pollController.trigger();
    expect(pollController.status.value).toBe('in_progress');
    expect(pollController.loading.value).toBe(true);
    expect(pollController.feedback.value?.message).toBe('正在处理中，请稍候');
    await vi.advanceTimersByTimeAsync(10);
    expect(statusChecker).toHaveBeenCalledTimes(1);
    expect(pollController.status.value).toBe('in_progress');
    await vi.advanceTimersByTimeAsync(10);
    expect(statusChecker).toHaveBeenCalledTimes(2);
    expect(pollController.status.value).toBe('succeeded');
    expect(inProgressFetch).toHaveBeenCalledTimes(1);
  });
});

describe('InteractionHost 组件', () => {
  it('点击触发 Command，加载中禁用并显示 Loading，成功后显示成功反馈', async () => {
    let resolveFetch: ((value: Response) => void) | undefined;
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation(
      () =>
        new Promise<Response>((resolve) => {
          resolveFetch = resolve;
        }),
    );
    const runtime = makeRuntime(fetchImpl);
    const wrapper = mount(InteractionHost, {
      props: { interaction: commandInteraction(), runtime, context: CONTEXT, label: '提交订单' },
    });
    expect(wrapper.attributes('data-status')).toBe('idle');
    await wrapper.find('.f9-interaction__trigger').trigger('click');
    await nextTick();
    expect(wrapper.find('.f9-interaction__trigger').attributes('disabled')).toBeDefined();
    expect(wrapper.find('.f9-interaction__loading').exists()).toBe(true);
    expect(wrapper.find('.f9-interaction__loading').text()).toContain('正在提交订单');
    resolveFetch?.(mockResponse({ body: succeededBody() }));
    await flushPromises();
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    expect(wrapper.attributes('data-status')).toBe('succeeded');
    expect(wrapper.find('.f9-interaction__feedback').text()).toContain('订单已提交');
    expect(wrapper.find('.f9-interaction__trigger').attributes('disabled')).toBeUndefined();
    wrapper.unmount();
  });

  it('确认对话框：点击后等待确认，确认后才提交', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: succeededBody() }));
    const runtime = makeRuntime(fetchImpl);
    const interaction = commandInteraction({
      feedback: {
        confirm: { title: '提交订单', message: '确认提交选中的订单？', confirm_label: '确认提交', cancel_label: '取消' },
        loading: { message: '正在提交订单...' },
      },
    });
    const wrapper = mount(InteractionHost, {
      props: { interaction, runtime, context: CONTEXT, label: '提交订单' },
    });
    await wrapper.find('.f9-interaction__trigger').trigger('click');
    await nextTick();
    expect(wrapper.find('.f9-interaction__confirm').exists()).toBe(true);
    expect(wrapper.text()).toContain('确认提交选中的订单？');
    expect(fetchImpl).not.toHaveBeenCalled();
    await wrapper.find('.f9-interaction__confirm-ok').trigger('click');
    await flushPromises();
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    expect(wrapper.attributes('data-status')).toBe('succeeded');
    expect(wrapper.text()).toContain('订单已提交');
    wrapper.unmount();
  });

  it('Rejected 显示业务原因，Failed 显示 correlation_id，OutcomeUnknown 提供确认入口且不重复提交', async () => {
    const rejectedFetch = vi.fn<typeof fetch>().mockResolvedValue(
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
    const rejectedWrapper = mount(InteractionHost, {
      props: { interaction: commandInteraction({ error_handling: [] }), runtime: makeRuntime(rejectedFetch), context: CONTEXT },
    });
    await rejectedWrapper.find('.f9-interaction__trigger').trigger('click');
    await flushPromises();
    expect(rejectedWrapper.attributes('data-status')).toBe('rejected');
    expect(rejectedWrapper.find('.f9-interaction__feedback').attributes('data-kind')).toBe('warning');
    expect(rejectedWrapper.text()).toContain('订单状态不允许提交');
    rejectedWrapper.unmount();

    const failedFetch = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 500,
        body: { code: 'OPERATION_FAILED', message: '内部错误', correlation_id: 'corr-host-500' },
      }),
    );
    const failedWrapper = mount(InteractionHost, {
      props: { interaction: commandInteraction(), runtime: makeRuntime(failedFetch), context: CONTEXT },
    });
    await failedWrapper.find('.f9-interaction__trigger').trigger('click');
    await flushPromises();
    expect(failedWrapper.attributes('data-status')).toBe('failed');
    expect(failedWrapper.text()).toContain('提交失败，请稍后重试');
    expect(failedWrapper.find('.f9-interaction__correlation').text()).toContain('corr-host-500');
    failedWrapper.unmount();

    const unknownFetch = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('network down'));
    const statusChecker = vi.fn<InteractionStatusChecker>().mockResolvedValue({
      status: 'Succeeded',
      correlation_id: 'corr-recovered',
    });
    const unknownRuntime = makeRuntime(unknownFetch, statusChecker);
    const unknownWrapper = mount(InteractionHost, {
      props: { interaction: commandInteraction(), runtime: unknownRuntime, context: CONTEXT },
    });
    await unknownWrapper.find('.f9-interaction__trigger').trigger('click');
    await flushPromises();
    expect(unknownWrapper.attributes('data-status')).toBe('outcome_unknown');
    expect(unknownWrapper.text()).toContain('提交结果待确认');
    expect(unknownWrapper.find('.f9-interaction__reconcile').exists()).toBe(true);
    expect(unknownFetch).toHaveBeenCalledTimes(1);
    await unknownWrapper.find('.f9-interaction__reconcile').trigger('click');
    await flushPromises();
    expect(unknownWrapper.attributes('data-status')).toBe('succeeded');
    expect(unknownWrapper.text()).toContain('订单已提交');
    expect(unknownFetch).toHaveBeenCalledTimes(1);
    expect(statusChecker).toHaveBeenCalledTimes(1);
    unknownWrapper.unmount();
  });

  it('未知 action type 拒绝执行并显示诊断，不发起任何请求', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: succeededBody() }));
    const runtime = makeRuntime(fetchImpl);
    const wrapper = mount(InteractionHost, {
      props: {
        interaction: {
          interaction_id: 'run_script',
          trigger: { type: 'click' },
          action: { type: 'run_script', script: 'alert(1)' },
        },
        runtime,
        context: CONTEXT,
      },
    });
    expect(wrapper.find('.f9-interaction__diagnostics').exists()).toBe(true);
    await wrapper.find('.f9-interaction__trigger').trigger('click');
    await flushPromises();
    expect(fetchImpl).not.toHaveBeenCalled();
    expect(wrapper.attributes('data-status')).toBe('invalid');
    expect(wrapper.text()).toContain('UNKNOWN_ACTION_TYPE');
    wrapper.unmount();
  });
});
