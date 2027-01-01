import type { Component } from 'vue';
import Alert from '../components/l1/Alert.vue';
import Button from '../components/l1/Button.vue';
import Checkbox from '../components/l1/Checkbox.vue';
import Container from '../components/l1/Container.vue';
import DatePicker from '../components/l1/DatePicker.vue';
import Dialog from '../components/l1/Dialog.vue';
import Input from '../components/l1/Input.vue';
import Radio from '../components/l1/Radio.vue';
import Select from '../components/l1/Select.vue';
import Tabs from '../components/l1/Tabs.vue';
import Text from '../components/l1/Text.vue';
import DataList from '../components/l2/DataList.vue';
import BusinessForm from '../components/l2/BusinessForm.vue';
import BusinessDetail from '../components/l2/BusinessDetail.vue';
import EmptyState from '../components/l2/EmptyState.vue';
import ErrorState from '../components/l2/ErrorState.vue';
import FieldDisplay from '../components/l2/FieldDisplay.vue';
import LoadingState from '../components/l2/LoadingState.vue';
import Pagination from '../components/l2/Pagination.vue';
import { listBuiltinManifests } from './builtin-allowlist';
import { registerComponent } from './registry';

export {
  BUILTIN_COMPONENT_IDS,
  expectedBuiltinPackageHash,
  listBuiltinManifests,
} from './builtin-allowlist';

const IMPLEMENTATIONS: Record<string, Component> = {
  'core.text': Text,
  'core.container': Container,
  'core.button': Button,
  'core.input': Input,
  'core.select': Select,
  'core.date_picker': DatePicker,
  'core.checkbox': Checkbox,
  'core.radio': Radio,
  'core.tabs': Tabs,
  'core.dialog': Dialog,
  'core.alert': Alert,
  'data.field_display': FieldDisplay,
  'data.data_list': DataList,
  'data.business_list': DataList,
  'form.form': BusinessForm,
  'detail.detail': BusinessDetail,
  'data.pagination': Pagination,
  'data.empty_state': EmptyState,
  'data.loading_state': LoadingState,
  'data.error_state': ErrorState,
};

/**
 * 通过正式 Manifest 注册全部内置 L1/L2 组件（走内置白名单校验）。
 */
export function registerBuiltinComponents(): void {
  for (const manifest of listBuiltinManifests()) {
    const component = IMPLEMENTATIONS[manifest.component_id];
    if (component) {
      registerComponent(manifest, component);
    }
  }
}
