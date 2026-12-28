import { nextTick } from 'vue';
import { mount } from '@vue/test-utils';
import { describe, expect, it } from 'vitest';
import Alert from '../src/ui-runtime/components/l1/Alert.vue';
import Button from '../src/ui-runtime/components/l1/Button.vue';
import Checkbox from '../src/ui-runtime/components/l1/Checkbox.vue';
import Container from '../src/ui-runtime/components/l1/Container.vue';
import DatePicker from '../src/ui-runtime/components/l1/DatePicker.vue';
import Dialog from '../src/ui-runtime/components/l1/Dialog.vue';
import Input from '../src/ui-runtime/components/l1/Input.vue';
import Radio from '../src/ui-runtime/components/l1/Radio.vue';
import Select from '../src/ui-runtime/components/l1/Select.vue';
import Tabs from '../src/ui-runtime/components/l1/Tabs.vue';
import Text from '../src/ui-runtime/components/l1/Text.vue';

describe('L1 基础组件', () => {
  it('Text 按 variant/tone 渲染语义化文本', () => {
    const wrapper = mount(Text, { props: { text: '页面标题', variant: 'heading', tone: 'danger' } });
    const heading = wrapper.find('h2');
    expect(heading.exists()).toBe(true);
    expect(heading.text()).toBe('页面标题');
    expect(heading.classes()).toContain('f9-text--heading');
    expect(heading.classes()).toContain('f9-text--danger');

    const caption = mount(Text, { props: { text: '说明', variant: 'caption' } });
    expect(caption.find('p').exists()).toBe(true);
  });

  it('Container 渲染标题、描述、默认插槽与 aria-label', () => {
    const wrapper = mount(Container, {
      props: { title: '信息卡片', description: '描述文本' },
      slots: { default: '<p class="inner">内容</p>' },
    });
    const section = wrapper.find('section.f9-container');
    expect(section.exists()).toBe(true);
    expect(section.attributes('aria-label')).toBe('信息卡片');
    expect(wrapper.find('h3').text()).toBe('信息卡片');
    expect(wrapper.find('.inner').text()).toBe('内容');
    expect(section.classes()).toContain('f9-container--padded');

    const compact = mount(Container, { props: { padded: false, tone: 'muted' } });
    expect(compact.find('section').classes()).not.toContain('f9-container--padded');
    expect(compact.find('section').classes()).toContain('f9-container--muted');
  });

  it('Button 支持点击事件、disabled/loading、原生语义与 aria', async () => {
    const wrapper = mount(Button, {
      props: { label: '提交订单', tone: 'primary', interaction_id: 'submit_order', aria_label: '提交' },
    });
    const button = wrapper.find('button');
    expect(button.attributes('type')).toBe('button');
    expect(button.attributes('aria-label')).toBe('提交');
    expect(button.attributes('data-interaction-id')).toBe('submit_order');
    await button.trigger('click');
    expect(wrapper.emitted('click')).toHaveLength(1);

    const disabled = mount(Button, { props: { label: '禁用', disabled: true } });
    expect(disabled.find('button').attributes('disabled')).toBeDefined();
    await disabled.find('button').trigger('click');
    expect(disabled.emitted('click')).toBeUndefined();

    const loading = mount(Button, { props: { label: '保存', loading: true } });
    expect(loading.find('button').attributes('disabled')).toBeDefined();
    expect(loading.find('button').attributes('aria-busy')).toBe('true');
    await loading.find('button').trigger('click');
    expect(loading.emitted('click')).toBeUndefined();
  });

  it('Input 支持输入/变更事件、label 关联、disabled/readonly 与错误状态', async () => {
    const wrapper = mount(Input, {
      props: {
        value: 'abc',
        label: '名称',
        placeholder: '请输入',
        required: true,
        name: 'name',
        type: 'text',
      },
    });
    const input = wrapper.find('input');
    const label = wrapper.find('label');
    expect(label.attributes('for')).toBe(input.attributes('id'));
    expect(input.attributes('placeholder')).toBe('请输入');
    expect(input.attributes('required')).toBeDefined();
    expect(input.attributes('name')).toBe('name');

    await input.setValue('xyz');
    expect(wrapper.emitted('update:value')?.[0]).toEqual(['xyz']);
    expect(wrapper.emitted('input')?.[0]).toEqual(['xyz']);
    await input.trigger('change');
    expect(wrapper.emitted('change')?.[0]).toEqual(['xyz']);
    await input.trigger('focus');
    await input.trigger('blur');
    expect(wrapper.emitted('focus')).toHaveLength(1);
    expect(wrapper.emitted('blur')).toHaveLength(1);

    const disabled = mount(Input, { props: { value: 'a', disabled: true } });
    const disabledInput = disabled.find('input');
    expect(disabledInput.attributes('disabled')).toBeDefined();
    (disabledInput.element as HTMLInputElement).value = 'changed';
    await disabledInput.trigger('input');
    await disabledInput.trigger('change');
    expect(disabled.emitted('update:value')).toBeUndefined();
    expect(disabled.emitted('change')).toBeUndefined();

    const readonly = mount(Input, { props: { value: 'fixed', readonly: true } });
    const readonlyInput = readonly.find('input');
    expect(readonlyInput.attributes('readonly')).toBeDefined();
    (readonlyInput.element as HTMLInputElement).value = 'changed';
    await readonlyInput.trigger('input');
    expect(readonly.emitted('update:value')).toBeUndefined();
    expect((readonlyInput.element as HTMLInputElement).value).toBe('fixed');

    const errored = mount(Input, { props: { value: '', error: '必填项' } });
    const errorInput = errored.find('input');
    expect(errorInput.attributes('aria-invalid')).toBe('true');
    const errorText = errored.find('.f9-field__error');
    expect(errorText.text()).toBe('必填项');
    expect(errorInput.attributes('aria-describedby')).toBe(errorText.attributes('id'));
  });

  it('Select 支持选项、数值回传、disabled/readonly 与错误状态', async () => {
    const options = [
      { value: 'a', label: '选项 A' },
      { value: 2, label: '选项 B' },
    ];
    const wrapper = mount(Select, {
      props: { value: 'a', options, label: '选择', required: true, name: 'choice' },
    });
    const select = wrapper.find('select');
    expect(wrapper.findAll('option')).toHaveLength(2);
    expect(select.attributes('required')).toBeDefined();

    await select.setValue('2');
    expect(wrapper.emitted('update:value')?.[0]).toEqual([2]);
    expect(wrapper.emitted('change')?.[0]).toEqual([2]);

    const disabled = mount(Select, { props: { options, disabled: true } });
    expect(disabled.find('select').attributes('disabled')).toBeDefined();

    const readonly = mount(Select, { props: { value: 'a', options, readonly: true } });
    const readonlySelect = readonly.find('select');
    expect(readonlySelect.attributes('aria-readonly')).toBe('true');
    await readonlySelect.setValue('2');
    expect(readonly.emitted('update:value')).toBeUndefined();
    expect((readonlySelect.element as HTMLSelectElement).value).toBe('a');

    const errored = mount(Select, { props: { options, error: '请选择' } });
    expect(errored.find('select').attributes('aria-invalid')).toBe('true');
    expect(errored.find('.f9-field__error').text()).toBe('请选择');
  });

  it('DatePicker 支持日期输入、min/max、disabled/readonly 与错误状态', async () => {
    const wrapper = mount(DatePicker, {
      props: { value: '2026-01-02', label: '日期', min: '2026-01-01', max: '2026-12-31', required: true },
    });
    const input = wrapper.find('input');
    expect(input.attributes('type')).toBe('date');
    expect(input.attributes('min')).toBe('2026-01-01');
    expect(input.attributes('max')).toBe('2026-12-31');
    expect(wrapper.find('label').attributes('for')).toBe(input.attributes('id'));

    (input.element as HTMLInputElement).value = '2026-02-03';
    await input.trigger('input');
    expect(wrapper.emitted('update:value')?.[0]).toEqual(['2026-02-03']);
    expect(wrapper.emitted('input')?.[0]).toEqual(['2026-02-03']);
    await input.trigger('change');
    expect(wrapper.emitted('change')?.[0]).toEqual(['2026-02-03']);

    const disabled = mount(DatePicker, { props: { value: '2026-01-02', disabled: true } });
    expect(disabled.find('input').attributes('disabled')).toBeDefined();
    const disabledInput = disabled.find('input');
    (disabledInput.element as HTMLInputElement).value = '2026-05-05';
    await disabledInput.trigger('input');
    expect(disabled.emitted('update:value')).toBeUndefined();

    const readonly = mount(DatePicker, { props: { value: '2026-01-02', readonly: true } });
    const readonlyInput = readonly.find('input');
    expect(readonlyInput.attributes('readonly')).toBeDefined();
    (readonlyInput.element as HTMLInputElement).value = '2026-05-05';
    await readonlyInput.trigger('input');
    expect(readonly.emitted('update:value')).toBeUndefined();
    expect((readonlyInput.element as HTMLInputElement).value).toBe('2026-01-02');

    const errored = mount(DatePicker, { props: { error: '日期非法' } });
    expect(errored.find('input').attributes('aria-invalid')).toBe('true');
  });

  it('Checkbox 支持勾选事件、disabled/readonly 与 indeterminate', async () => {
    const wrapper = mount(Checkbox, { props: { checked: false, label: '同意', name: 'agree' } });
    const input = wrapper.find('input');
    expect(input.attributes('type')).toBe('checkbox');
    expect(input.attributes('name')).toBe('agree');
    await input.setValue(true);
    expect(wrapper.emitted('update:checked')?.[0]).toEqual([true]);
    expect(wrapper.emitted('change')?.[0]).toEqual([true]);

    const disabled = mount(Checkbox, { props: { checked: false, disabled: true } });
    const disabledInput = disabled.find('input');
    expect(disabledInput.attributes('disabled')).toBeDefined();
    const disabledEl = disabledInput.element as HTMLInputElement;
    disabledEl.checked = true;
    disabledEl.dispatchEvent(new Event('change'));
    expect(disabled.emitted('update:checked')).toBeUndefined();
    expect(disabledEl.checked).toBe(false);

    const readonly = mount(Checkbox, { props: { checked: false, readonly: true } });
    const readonlyInput = readonly.find('input');
    expect(readonlyInput.attributes('aria-readonly')).toBe('true');
    (readonlyInput.element as HTMLInputElement).checked = true;
    await readonlyInput.trigger('change');
    expect(readonly.emitted('update:checked')).toBeUndefined();

    const indeterminate = mount(Checkbox, { props: { indeterminate: true } });
    expect(indeterminate.find('input').attributes('aria-checked')).toBe('mixed');
  });

  it('Radio 支持分组选中、变更事件与 disabled/readonly', async () => {
    const selected = mount(Radio, { props: { value: 'b', option_value: 'b', label: 'B', name: 'group' } });
    expect((selected.find('input').element as HTMLInputElement).checked).toBe(true);
    expect(selected.find('input').attributes('name')).toBe('group');

    const wrapper = mount(Radio, { props: { value: 'a', option_value: 'b', label: 'B' } });
    const input = wrapper.find('input');
    expect(input.attributes('type')).toBe('radio');
    await input.setValue();
    expect(wrapper.emitted('update:value')?.[0]).toEqual(['b']);
    expect(wrapper.emitted('change')?.[0]).toEqual(['b']);

    const disabled = mount(Radio, { props: { value: 'a', option_value: 'b', disabled: true } });
    expect(disabled.find('input').attributes('disabled')).toBeDefined();
    const disabledInput = disabled.find('input');
    (disabledInput.element as HTMLInputElement).checked = true;
    await disabledInput.trigger('change');
    expect(disabled.emitted('update:value')).toBeUndefined();

    const readonly = mount(Radio, { props: { value: 'a', option_value: 'b', readonly: true } });
    const readonlyInput = readonly.find('input');
    expect(readonlyInput.attributes('aria-readonly')).toBe('true');
    (readonlyInput.element as HTMLInputElement).checked = true;
    await readonlyInput.trigger('change');
    expect(readonly.emitted('update:value')).toBeUndefined();
  });

  it('Tabs 支持点击、键盘方向键/Home/End、禁用跳过与 aria 语义', async () => {
    const tabs = [
      { id: 'a', label: '标签 A' },
      { id: 'b', label: '标签 B' },
      { id: 'c', label: '标签 C', disabled: true },
    ];
    const wrapper = mount(Tabs, { props: { tabs, active: 'a', aria_label: '详情标签' } });
    const tablist = wrapper.find('[role="tablist"]');
    expect(tablist.attributes('aria-label')).toBe('详情标签');
    const buttons = wrapper.findAll('[role="tab"]');
    expect(buttons).toHaveLength(3);
    expect(buttons[0]?.attributes('aria-selected')).toBe('true');
    expect(buttons[0]?.attributes('tabindex')).toBe('0');
    expect(buttons[1]?.attributes('aria-selected')).toBe('false');
    expect(buttons[1]?.attributes('tabindex')).toBe('-1');
    expect(wrapper.find('[role="tabpanel"]').exists()).toBe(true);

    await buttons[1]?.trigger('click');
    expect(wrapper.emitted('update:active')?.[0]).toEqual(['b']);
    expect(wrapper.emitted('change')?.[0]).toEqual(['b']);

    await buttons[2]?.trigger('click');
    expect(wrapper.emitted('update:active')).toHaveLength(1);

    await buttons[1]?.trigger('keydown', { key: 'ArrowRight' });
    expect(wrapper.emitted('update:active')?.[1]).toEqual(['a']);

    await buttons[0]?.trigger('keydown', { key: 'ArrowLeft' });
    expect(wrapper.emitted('update:active')?.[2]).toEqual(['b']);

    await buttons[1]?.trigger('keydown', { key: 'Home' });
    expect(wrapper.emitted('update:active')?.[3]).toEqual(['a']);

    await buttons[0]?.trigger('keydown', { key: 'End' });
    expect(wrapper.emitted('update:active')?.[4]).toEqual(['b']);
  });

  it('Dialog 支持 open 控制、关闭事件、Escape、closable 与 aria 语义', async () => {
    const closed = mount(Dialog, { props: { open: false, title: '确认' } });
    expect(closed.find('[role="dialog"]').exists()).toBe(false);

    const wrapper = mount(Dialog, {
      props: { open: true, title: '确认提交', closable: true, size: 'lg' },
      slots: { default: '<p class="dialog-body">内容</p>', footer: '<button>确定</button>' },
    });
    await nextTick();
    const dialog = wrapper.find('[role="dialog"]');
    expect(dialog.exists()).toBe(true);
    expect(dialog.attributes('aria-modal')).toBe('true');
    expect(dialog.attributes('aria-labelledby')).toBe(wrapper.find('h2').attributes('id'));
    expect(wrapper.find('.dialog-body').text()).toBe('内容');
    expect(wrapper.find('.f9-dialog__footer').exists()).toBe(true);

    const closeButton = wrapper.find('.f9-dialog__close');
    expect(closeButton.attributes('aria-label')).toBe('关闭对话框');
    await closeButton.trigger('click');
    expect(wrapper.emitted('update:open')?.[0]).toEqual([false]);
    expect(wrapper.emitted('close')).toHaveLength(1);

    await dialog.trigger('keydown', { key: 'Escape' });
    expect(wrapper.emitted('close')).toHaveLength(2);

    const nonClosable = mount(Dialog, { props: { open: true, title: '只读', closable: false } });
    expect(nonClosable.find('.f9-dialog__close').exists()).toBe(false);
    await nonClosable.find('[role="dialog"]').trigger('keydown', { key: 'Escape' });
    expect(nonClosable.emitted('close')).toBeUndefined();
  });

  it('Alert 支持 tone 语义、role/aria-live、可关闭与默认插槽', async () => {
    const error = mount(Alert, {
      props: { tone: 'error', title: '提交失败', message: '请检查表单', dismissible: true },
    });
    const box = error.find('.f9-alert');
    expect(box.attributes('role')).toBe('alert');
    expect(box.attributes('aria-live')).toBe('assertive');
    expect(error.text()).toContain('提交失败');
    expect(error.text()).toContain('请检查表单');
    const close = error.find('.f9-alert__close');
    expect(close.attributes('aria-label')).toBe('关闭提示');
    await close.trigger('click');
    expect(error.emitted('close')).toHaveLength(1);

    const info = mount(Alert, {
      props: { tone: 'info', title: '提示' },
      slots: { default: '<span class="slot-text">附加内容</span>' },
    });
    expect(info.find('.f9-alert').attributes('role')).toBe('status');
    expect(info.find('.f9-alert').attributes('aria-live')).toBe('polite');
    expect(info.find('.slot-text').text()).toBe('附加内容');
    expect(info.find('.f9-alert__close').exists()).toBe(false);
  });
});
