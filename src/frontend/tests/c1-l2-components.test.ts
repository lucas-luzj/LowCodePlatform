import { mount } from '@vue/test-utils';
import { describe, expect, it } from 'vitest';
import DataList from '../src/ui-runtime/components/l2/DataList.vue';
import EmptyState from '../src/ui-runtime/components/l2/EmptyState.vue';
import ErrorState from '../src/ui-runtime/components/l2/ErrorState.vue';
import FieldDisplay from '../src/ui-runtime/components/l2/FieldDisplay.vue';
import LoadingState from '../src/ui-runtime/components/l2/LoadingState.vue';
import Pagination from '../src/ui-runtime/components/l2/Pagination.vue';

const columns = [
  { field_id: 'id', title: '订单号' },
  { field_id: 'customer', title: '客户' },
  { field_id: 'amount', title: '金额', format: 'money' as const },
  { field_id: 'order_date', title: '日期', format: 'date' as const },
];

const rows = [
  { id: 'SO-1', customer: '甲公司', amount: 1234.5, order_date: '2026-01-02T10:00:00Z' },
  { id: 'SO-2', customer: '乙公司', amount: 88, order_date: '2026-02-03' },
];

describe('L2 数据组件', () => {
  it('FieldDisplay 支持标签、格式化与空值展示', () => {
    const money = mount(FieldDisplay, { props: { label: '金额', value: 1234.5, format: 'money' } });
    expect(money.text()).toContain('金额');
    expect(money.text()).toContain('¥1234.50');

    const date = mount(FieldDisplay, { props: { label: '日期', value: '2026-01-02T10:00:00Z', format: 'date' } });
    expect(date.text()).toContain('2026-01-02');

    const bool = mount(FieldDisplay, { props: { label: '启用', value: true, format: 'boolean' } });
    expect(bool.text()).toContain('是');

    const empty = mount(FieldDisplay, { props: { label: '备注', value: null, empty_text: '无' } });
    expect(empty.text()).toContain('无');

    const hiddenLabel = mount(FieldDisplay, { props: { label: '隐藏标签', value: '值', hide_label: true } });
    expect(hiddenLabel.find('.f9-field-display__label').exists()).toBe(false);
    expect(hiddenLabel.text()).toContain('值');
  });

  it('DataList 渲染列定义、表格行与移动卡片视图', () => {
    const wrapper = mount(DataList, {
      props: {
        title: '订单列表',
        binding_id: 'orders_binding',
        page_size: 20,
        columns,
        rows,
      },
    });
    const section = wrapper.find('section.f9-datalist');
    expect(section.attributes('data-binding-id')).toBe('orders_binding');
    expect(section.attributes('data-page-size')).toBe('20');
    expect(section.classes()).toContain('f9-datalist--auto');
    expect(wrapper.find('.f9-datalist__title').text()).toBe('订单列表');

    const headers = wrapper.findAll('th');
    expect(headers.map((th) => th.text())).toEqual(['订单号', '客户', '金额', '日期']);

    const tableRows = wrapper.findAll('tbody tr');
    expect(tableRows).toHaveLength(2);
    expect(tableRows[0]?.text()).toContain('SO-1');
    expect(tableRows[0]?.text()).toContain('甲公司');
    expect(tableRows[0]?.text()).toContain('¥1234.50');
    expect(tableRows[0]?.text()).toContain('2026-01-02');

    const cards = wrapper.findAll('.f9-datalist__card');
    expect(cards).toHaveLength(2);
    expect(cards[1]?.text()).toContain('SO-2');
    expect(cards[1]?.text()).toContain('乙公司');
  });

  it('DataList 未提供列定义时从行数据推导列', () => {
    const wrapper = mount(DataList, { props: { rows: [{ id: '1', name: '示例' }] } });
    expect(wrapper.findAll('th').map((th) => th.text())).toEqual(['id', 'name']);
    expect(wrapper.find('tbody tr').text()).toContain('示例');
  });

  it('DataList 支持 loading / error / empty 状态', async () => {
    const loading = mount(DataList, { props: { loading: true, loading_text: '正在加载订单' } });
    const loadingBox = loading.find('.f9-loading');
    expect(loadingBox.exists()).toBe(true);
    expect(loadingBox.attributes('role')).toBe('status');
    expect(loadingBox.attributes('aria-busy')).toBe('true');
    expect(loadingBox.text()).toContain('正在加载订单');
    expect(loading.find('table').exists()).toBe(false);

    const error = mount(DataList, { props: { error: '网络异常' } });
    const errorBox = error.find('.f9-error-state');
    expect(errorBox.exists()).toBe(true);
    expect(errorBox.attributes('role')).toBe('alert');
    expect(errorBox.text()).toContain('网络异常');
    await errorBox.find('button').trigger('click');
    expect(error.emitted('retry')).toHaveLength(1);

    const empty = mount(DataList, { props: { rows: [], empty_text: '没有订单' } });
    expect(empty.find('.f9-empty').exists()).toBe(true);
    expect(empty.find('.f9-empty').text()).toContain('没有订单');
    expect(empty.find('table').exists()).toBe(false);
  });

  it('DataList 支持行点击、键盘行操作事件与行操作按钮', async () => {
    const wrapper = mount(DataList, {
      props: {
        columns,
        rows,
        row_actions: [
          { id: 'view', label: '查看' },
          { id: 'delete', label: '删除', tone: 'danger' },
        ],
      },
    });

    const firstRow = wrapper.find('tbody tr');
    await firstRow.trigger('click');
    expect(wrapper.emitted('row-click')?.[0]?.[0]).toEqual({ row: rows[0], index: 0 });
    await firstRow.trigger('keydown', { key: 'Enter' });
    expect(wrapper.emitted('row-click')?.[1]?.[0]).toEqual({ row: rows[0], index: 0 });

    const actionButtons = firstRow.findAll('.f9-datalist__action');
    expect(actionButtons).toHaveLength(2);
    expect(actionButtons[1]?.classes()).toContain('f9-datalist__action--danger');
    await actionButtons[0]?.trigger('click');
    expect(wrapper.emitted('row-action')?.[0]?.[0]).toEqual({
      action: 'view',
      row: rows[0],
      index: 0,
    });
    expect(wrapper.emitted('row-click')).toHaveLength(2);
  });

  it('DataList 支持单元格插槽与 cards 视图模式', () => {
    const wrapper = mount(DataList, {
      props: { columns, rows, view_mode: 'cards' },
      slots: { 'cell-customer': '<span class="custom-cell">自定义客户</span>' },
    });
    expect(wrapper.find('section.f9-datalist').classes()).toContain('f9-datalist--cards');
    expect(wrapper.findAll('.custom-cell').length).toBeGreaterThan(0);
    expect(wrapper.find('.custom-cell').text()).toBe('自定义客户');
  });

  it('DataList 支持 row-actions 插槽渲染行操作', () => {
    const wrapper = mount(DataList, {
      props: { columns, rows },
      slots: { 'row-actions': '<button class="slot-action" type="button">插槽操作</button>' },
    });
    expect(wrapper.findAll('th').map((th) => th.text())).toContain('操作');
    expect(wrapper.findAll('.slot-action').length).toBeGreaterThan(0);
    expect(wrapper.find('.slot-action').text()).toBe('插槽操作');
  });

  it('Pagination 支持 page/page_size/total_count/has_more 与事件', async () => {
    const wrapper = mount(Pagination, {
      props: { page: 1, page_size: 20, total_count: 100, has_more: false },
    });
    const nav = wrapper.find('nav');
    expect(nav.attributes('aria-label')).toBe('分页');
    expect(wrapper.text()).toContain('第 1 页');
    expect(wrapper.text()).toContain('每页 20 条');
    expect(wrapper.text()).toContain('共 100 条');

    const buttons = wrapper.findAll('button');
    const prev = buttons[0];
    const next = buttons[1];
    expect(prev?.attributes('disabled')).toBeDefined();
    expect(next?.attributes('disabled')).toBeUndefined();
    expect(prev?.attributes('aria-label')).toBe('上一页');
    expect(next?.attributes('aria-label')).toBe('下一页');

    await prev?.trigger('click');
    expect(wrapper.emitted('prev')).toBeUndefined();

    await next?.trigger('click');
    expect(wrapper.emitted('update:page')?.[0]).toEqual([2]);
    expect(wrapper.emitted('next')?.[0]).toEqual([2]);
    expect(wrapper.emitted('change')?.[0]).toEqual([{ page: 2, page_size: 20 }]);

    const page2 = mount(Pagination, {
      props: { page: 2, page_size: 20, total_count: 100, has_more: false },
    });
    const page2Buttons = page2.findAll('button');
    expect(page2Buttons[0]?.attributes('disabled')).toBeUndefined();
    await page2Buttons[0]?.trigger('click');
    expect(page2.emitted('update:page')?.[0]).toEqual([1]);
    expect(page2.emitted('prev')?.[0]).toEqual([1]);
    expect(page2.emitted('change')?.[0]).toEqual([{ page: 1, page_size: 20 }]);
  });

  it('Pagination 在 has_more 为 true 时允许继续翻页', async () => {
    const wrapper = mount(Pagination, {
      props: { page: 1, page_size: 10, total_count: 0, has_more: true },
    });
    const next = wrapper.findAll('button')[1];
    expect(next?.attributes('disabled')).toBeUndefined();
    await next?.trigger('click');
    expect(wrapper.emitted('update:page')?.[0]).toEqual([2]);
    expect(wrapper.emitted('next')?.[0]).toEqual([2]);

    const lastPage = mount(Pagination, {
      props: { page: 1, page_size: 10, total_count: 0, has_more: false },
    });
    expect(lastPage.findAll('button')[1]?.attributes('disabled')).toBeDefined();
  });

  it('EmptyState / LoadingState / ErrorState 状态组件', async () => {
    const empty = mount(EmptyState, {
      props: { title: '没有记录', description: '请调整筛选条件', action_label: '新建' },
    });
    expect(empty.attributes('role')).toBe('status');
    expect(empty.text()).toContain('没有记录');
    expect(empty.text()).toContain('请调整筛选条件');
    await empty.find('button').trigger('click');
    expect(empty.emitted('action')).toHaveLength(1);

    const emptyDefault = mount(EmptyState);
    expect(emptyDefault.text()).toContain('暂无数据');

    const loading = mount(LoadingState, { props: { size: 'lg' } });
    expect(loading.attributes('role')).toBe('status');
    expect(loading.attributes('aria-busy')).toBe('true');
    expect(loading.classes()).toContain('f9-loading--lg');
    expect(loading.text()).toContain('加载中');

    const error = mount(ErrorState, {
      props: { title: '请求失败', message: '服务不可用', code: 'E_NETWORK' },
    });
    expect(error.attributes('role')).toBe('alert');
    expect(error.text()).toContain('请求失败');
    expect(error.text()).toContain('服务不可用');
    expect(error.text()).toContain('E_NETWORK');
    await error.find('button').trigger('click');
    expect(error.emitted('retry')).toHaveLength(1);

    const noRetry = mount(ErrorState, { props: { retryable: false } });
    expect(noRetry.find('button').exists()).toBe(false);
  });
});
