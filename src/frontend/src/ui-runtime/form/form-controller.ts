import { computed, ref } from 'vue';
import type { ComputedRef, Ref } from 'vue';
import type { Diagnostic } from '../../shared/contracts';
import type {
  BusinessRecordResult,
  DataAdapterError,
  FormDataSource,
} from '../data-adapters';
import {
  createClientValidationError,
  createPreconditionRequiredError,
  formatEtag,
  isPlainRecord,
  mapApiError,
} from '../data-adapters';
import type {
  ChildRows,
  FormDefinition,
  FormFieldDefinition,
  FormSubmitContext,
  FormSubmitOutcome,
  FormSubmitPayload,
  FormSubmitResult,
  FormVisibilityRule,
} from './types';
import {
  buildInitialChildRows,
  buildInitialValues,
  buildRecordPayload,
  createEmptyChildRow,
  evaluateVisibility,
  groupedVisibleFields,
  mapServerDiagnostics,
  validateFormValues,
} from './form-validation';
import type { VisibleFieldGroup } from './form-validation';

export type FormStatus =
  | 'idle'
  | 'loading'
  | 'ready'
  | 'submitting'
  | 'success'
  | 'validation_error'
  | 'error'
  | 'conflict'
  | 'forbidden';

export interface FormControllerOptions {
  definition: FormDefinition;
  dataSource?: FormDataSource;
  onSubmit?: (
    payload: FormSubmitPayload,
    context: FormSubmitContext,
  ) => Promise<FormSubmitResult | BusinessRecordResult | void> | FormSubmitResult | BusinessRecordResult | void;
  initialValues?: Record<string, unknown>;
  initialChildRows?: ChildRows;
  recordId?: string;
  expectedVersion?: number;
  mode?: 'create' | 'edit';
  entityCode?: string;
}

export interface FormController {
  status: Ref<FormStatus>;
  error: Ref<DataAdapterError | null>;
  values: Ref<Record<string, unknown>>;
  childRows: Ref<ChildRows>;
  errors: Ref<Record<string, string[]>>;
  diagnosticsByPath: Ref<Record<string, Diagnostic[]>>;
  generalErrors: Ref<Diagnostic[]>;
  recordId: Ref<string | null>;
  recordVersion: Ref<number | null>;
  etag: ComputedRef<string | null>;
  conflict: ComputedRef<boolean>;
  visibleGroups: ComputedRef<VisibleFieldGroup[]>;
  visibleChildFields: (relationshipId: string, row: Record<string, unknown>) => FormFieldDefinition[];
  setValue: (fieldId: string, value: unknown) => void;
  setChildValue: (relationshipId: string, index: number, fieldId: string, value: unknown) => void;
  addChildRow: (relationshipId: string, initial?: Record<string, unknown>) => boolean;
  removeChildRow: (relationshipId: string, index: number) => boolean;
  validate: () => boolean;
  fieldErrors: (path: string) => string[];
  applyServerDiagnostics: (diagnostics: Diagnostic[]) => { mappedPaths: string[]; unmapped: Diagnostic[] };
  loadRecord: () => Promise<boolean>;
  submit: () => Promise<FormSubmitOutcome>;
  reset: () => void;
  clearErrors: () => void;
  isVisible: (rule: FormVisibilityRule | undefined) => boolean;
}

function isRecordLike(value: unknown): value is BusinessRecordResult {
  return isPlainRecord(value) && typeof value['id'] === 'string' && typeof value['version'] === 'number';
}

function extractRecord(
  result: FormSubmitResult | BusinessRecordResult | void | undefined,
): BusinessRecordResult | undefined {
  if (!result || !isPlainRecord(result)) {
    return undefined;
  }
  if ('record' in result && result['record'] !== undefined) {
    return isRecordLike(result['record']) ? result['record'] : undefined;
  }
  return isRecordLike(result) ? result : undefined;
}

function removeErrorPrefix(
  errors: Record<string, string[]>,
  diagnostics: Record<string, Diagnostic[]>,
  prefix: string,
): { nextErrors: Record<string, string[]>; nextDiagnostics: Record<string, Diagnostic[]> } {
  const nextErrors: Record<string, string[]> = {};
  for (const [key, value] of Object.entries(errors)) {
    if (!key.startsWith(prefix)) {
      nextErrors[key] = value;
    }
  }
  const nextDiagnostics: Record<string, Diagnostic[]> = {};
  for (const [key, value] of Object.entries(diagnostics)) {
    if (!key.startsWith(prefix)) {
      nextDiagnostics[key] = value;
    }
  }
  return { nextErrors, nextDiagnostics };
}

export function createFormController(options: FormControllerOptions): FormController {
  const { definition } = options;
  const status = ref<FormStatus>('idle');
  const error = ref<DataAdapterError | null>(null);
  const values = ref<Record<string, unknown>>(buildInitialValues(definition, options.initialValues));
  const childRows = ref<ChildRows>(buildInitialChildRows(definition, options.initialChildRows));
  const errors = ref<Record<string, string[]>>({});
  const diagnosticsByPath = ref<Record<string, Diagnostic[]>>({});
  const generalErrors = ref<Diagnostic[]>([]);
  const recordId = ref<string | null>(options.recordId ?? null);
  const recordVersion = ref<number | null>(options.expectedVersion ?? null);
  const mode = ref<'create' | 'edit'>(options.mode ?? (options.recordId ? 'edit' : 'create'));

  const entityCode = options.entityCode ?? definition.entity_code ?? definition.entity_id;

  const etag = computed<string | null>(() => {
    return recordVersion.value !== null ? formatEtag(recordVersion.value) : null;
  });
  const conflict = computed(() => status.value === 'conflict');
  const visibleGroups = computed<VisibleFieldGroup[]>(() => groupedVisibleFields(definition, values.value));

  function clearFieldError(path: string): void {
    if (errors.value[path]) {
      const next = { ...errors.value };
      delete next[path];
      errors.value = next;
    }
    if (diagnosticsByPath.value[path]) {
      const next = { ...diagnosticsByPath.value };
      delete next[path];
      diagnosticsByPath.value = next;
    }
  }

  function setValue(fieldId: string, value: unknown): void {
    values.value = { ...values.value, [fieldId]: value };
    clearFieldError(fieldId);
  }

  function setChildValue(relationshipId: string, index: number, fieldId: string, value: unknown): void {
    const rows = childRows.value[relationshipId];
    if (!rows || index < 0 || index >= rows.length) {
      return;
    }
    const nextRows = rows.map((row, rowIndex) => (rowIndex === index ? { ...row, [fieldId]: value } : row));
    childRows.value = { ...childRows.value, [relationshipId]: nextRows };
    clearFieldError(`${relationshipId}[${index}].${fieldId}`);
  }

  function addChildRow(relationshipId: string, initial?: Record<string, unknown>): boolean {
    const child = definition.children.find((item) => item.relationship_id === relationshipId);
    if (!child || !child.allow_add) {
      return false;
    }
    const rows = childRows.value[relationshipId] ?? [];
    if (rows.length >= child.max_rows) {
      return false;
    }
    const row: Record<string, unknown> = {
      ...createEmptyChildRow(child),
      ...(initial ?? {}),
    };
    childRows.value = { ...childRows.value, [relationshipId]: [...rows, row] };
    return true;
  }

  function removeChildRow(relationshipId: string, index: number): boolean {
    const child = definition.children.find((item) => item.relationship_id === relationshipId);
    if (!child || !child.allow_remove) {
      return false;
    }
    const rows = childRows.value[relationshipId] ?? [];
    if (index < 0 || index >= rows.length) {
      return false;
    }
    if (rows.length - 1 < child.min_rows) {
      return false;
    }
    const nextRows = rows.filter((_row, rowIndex) => rowIndex !== index);
    childRows.value = { ...childRows.value, [relationshipId]: nextRows };
    const cleaned = removeErrorPrefix(errors.value, diagnosticsByPath.value, relationshipId);
    errors.value = cleaned.nextErrors;
    diagnosticsByPath.value = cleaned.nextDiagnostics;
    return true;
  }

  function validate(): boolean {
    const result = validateFormValues(definition, values.value, childRows.value);
    errors.value = result.errors;
    diagnosticsByPath.value = {};
    generalErrors.value = [];
    return result.valid;
  }

  function clearErrors(): void {
    errors.value = {};
    diagnosticsByPath.value = {};
    generalErrors.value = [];
  }

  function fieldErrors(path: string): string[] {
    return errors.value[path] ?? [];
  }

  function applyServerDiagnostics(diagnostics: Diagnostic[]): { mappedPaths: string[]; unmapped: Diagnostic[] } {
    const mapped = mapServerDiagnostics(diagnostics, definition);
    const nextErrors: Record<string, string[]> = { ...errors.value };
    const nextDiagnostics: Record<string, Diagnostic[]> = { ...diagnosticsByPath.value };
    const mappedPaths: string[] = [];
    for (const [path, items] of Object.entries(mapped.fieldErrors)) {
      mappedPaths.push(path);
      nextDiagnostics[path] = items;
      const messages = items.map((item) => item.message);
      const existing = nextErrors[path] ?? [];
      const merged = [...existing];
      for (const message of messages) {
        if (!merged.includes(message)) {
          merged.push(message);
        }
      }
      nextErrors[path] = merged;
    }
    errors.value = nextErrors;
    diagnosticsByPath.value = nextDiagnostics;
    generalErrors.value = mapped.general;
    if (mapped.general.length > 0) {
      const generalMessages = mapped.general.map((item) => item.message);
      const existing = errors.value['__general'] ?? [];
      errors.value = { ...errors.value, __general: [...new Set([...existing, ...generalMessages])] };
    }
    return { mappedPaths, unmapped: mapped.general };
  }

  function visibleChildFields(relationshipId: string, row: Record<string, unknown>): FormFieldDefinition[] {
    const child = definition.children.find((item) => item.relationship_id === relationshipId);
    if (!child) {
      return [];
    }
    return child.fields.filter((field) => field.permission !== 'hidden' && evaluateVisibility(field.visible_when, row));
  }

  function isVisible(rule: FormVisibilityRule | undefined): boolean {
    return evaluateVisibility(rule, values.value);
  }

  async function loadRecord(): Promise<boolean> {
    if (!options.dataSource?.load || !recordId.value) {
      return false;
    }
    status.value = 'loading';
    error.value = null;
    try {
      const record = await options.dataSource.load(entityCode, recordId.value, {});
      const loaded: Record<string, unknown> = buildInitialValues(definition);
      for (const field of definition.fields) {
        if (field.permission === 'hidden' || field.permission === 'write_only') {
          continue;
        }
        if (Object.prototype.hasOwnProperty.call(record.data, field.field_id)) {
          loaded[field.field_id] = record.data[field.field_id];
        }
      }
      values.value = loaded;
      const nextChildren: ChildRows = {};
      for (const child of definition.children) {
        const rawRows = record.children?.[child.relationship_id] ?? [];
        nextChildren[child.relationship_id] = rawRows.map((row) => {
          const data: Record<string, unknown> = {};
          for (const field of child.fields) {
            if (field.permission === 'hidden' || field.permission === 'write_only') {
              continue;
            }
            if (Object.prototype.hasOwnProperty.call(row.data, field.field_id)) {
              data[field.field_id] = row.data[field.field_id];
            }
          }
          return data;
        });
      }
      childRows.value = nextChildren;
      recordId.value = record.id;
      recordVersion.value = record.version;
      clearErrors();
      status.value = 'ready';
      return true;
    } catch (loadError) {
      const mapped = mapApiError(loadError);
      error.value = mapped;
      status.value = mapped.kind === 'forbidden' || mapped.kind === 'unauthorized' ? 'forbidden' : 'error';
      return false;
    }
  }

  async function submit(): Promise<FormSubmitOutcome> {
    if (status.value === 'submitting') {
      return { ok: false, reason: 'error', error: error.value };
    }
    const valid = validate();
    if (!valid) {
      status.value = 'validation_error';
      return { ok: false, reason: 'validation' };
    }
    const payload = buildRecordPayload(definition, values.value, childRows.value);
    const expectedVersion = recordVersion.value ?? undefined;
    if (mode.value === 'edit' && (expectedVersion === undefined || expectedVersion < 1)) {
      const preconditionError = createPreconditionRequiredError(
        '缺少版本信息（If-Match/expected_version），按 A-2 契约拒绝覆盖，请刷新后重试',
      );
      error.value = preconditionError;
      status.value = 'error';
      return { ok: false, reason: 'precondition', error: preconditionError };
    }
    const context: FormSubmitContext = {
      mode: mode.value,
      entityId: definition.entity_id,
      entityCode,
    };
    if (recordId.value) {
      context.recordId = recordId.value;
    }
    if (expectedVersion !== undefined) {
      context.expectedVersion = expectedVersion;
      context.ifMatch = formatEtag(expectedVersion);
    }
    status.value = 'submitting';
    error.value = null;
    generalErrors.value = [];
    try {
      let result: FormSubmitResult | BusinessRecordResult | void;
      if (options.onSubmit) {
        result = await options.onSubmit(payload, context);
      } else if (options.dataSource) {
        if (mode.value === 'edit') {
          if (!options.dataSource.update || !recordId.value || expectedVersion === undefined) {
            throw createClientValidationError('FORM_UPDATE_UNAVAILABLE', '数据源不支持更新或缺少记录标识');
          }
          result = await options.dataSource.update(entityCode, recordId.value, payload.data, expectedVersion, {});
        } else {
          if (!options.dataSource.create) {
            throw createClientValidationError('FORM_CREATE_UNAVAILABLE', '数据源不支持创建');
          }
          result = await options.dataSource.create(entityCode, payload, {});
        }
      } else {
        throw createClientValidationError('FORM_SUBMIT_UNAVAILABLE', '未注入 onSubmit 或 dataSource');
      }
      const record = extractRecord(result);
      if (record) {
        recordId.value = record.id;
        recordVersion.value = record.version;
      }
      status.value = 'success';
      return { ok: true, record };
    } catch (submitError) {
      const mapped = mapApiError(submitError);
      error.value = mapped;
      if (mapped.kind === 'conflict') {
        status.value = 'conflict';
        return { ok: false, reason: 'conflict', error: mapped };
      }
      if (mapped.kind === 'precondition_required') {
        status.value = 'error';
        return { ok: false, reason: 'precondition', error: mapped };
      }
      if (mapped.kind === 'forbidden' || mapped.kind === 'unauthorized') {
        status.value = 'forbidden';
        return { ok: false, reason: 'forbidden', error: mapped };
      }
      if (mapped.kind === 'unprocessable' || mapped.status === 422) {
        if (mapped.diagnostics.length > 0) {
          applyServerDiagnostics(mapped.diagnostics);
        }
        status.value = 'validation_error';
        return { ok: false, reason: 'validation', error: mapped };
      }
      status.value = 'error';
      return { ok: false, reason: 'error', error: mapped };
    }
  }

  function reset(): void {
    values.value = buildInitialValues(definition, options.initialValues);
    childRows.value = buildInitialChildRows(definition, options.initialChildRows);
    clearErrors();
    error.value = null;
    status.value = 'idle';
    if (options.mode === undefined && options.recordId === undefined) {
      recordVersion.value = null;
    }
  }

  return {
    status,
    error,
    values,
    childRows,
    errors,
    diagnosticsByPath,
    generalErrors,
    recordId,
    recordVersion,
    etag,
    conflict,
    visibleGroups,
    visibleChildFields,
    setValue,
    setChildValue,
    addChildRow,
    removeChildRow,
    validate,
    fieldErrors,
    applyServerDiagnostics,
    loadRecord,
    submit,
    reset,
    clearErrors,
    isVisible,
  };
}

export const useForm = createFormController;
