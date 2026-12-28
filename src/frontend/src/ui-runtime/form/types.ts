import type { Diagnostic } from '../../shared/contracts';
import type { BqmFilterOperator } from '../data-adapters';
import type {
  FieldConstraints,
  FieldDefinition,
  FieldPermissionLevel,
  FieldType,
  FieldTypeConfig,
} from '../data-adapters';
import type { BusinessRecordResult } from '../data-adapters';

export type FormControlType =
  | 'text'
  | 'textarea'
  | 'email'
  | 'tel'
  | 'number'
  | 'checkbox'
  | 'select'
  | 'date'
  | 'datetime'
  | 'reference'
  | 'file'
  | 'json';

export interface FormVisibilityCondition {
  field_id: string;
  operator: BqmFilterOperator;
  value?: unknown;
  values?: unknown[];
}

export interface FormVisibilityRule {
  mode: 'all' | 'any';
  conditions: FormVisibilityCondition[];
}

export interface FormFieldDefinition {
  field_id: string;
  label: string;
  field_type: FieldType;
  control: FormControlType;
  required: boolean;
  readonly: boolean;
  disabled: boolean;
  permission: FieldPermissionLevel;
  default_value?: unknown;
  group?: string;
  visible_when?: FormVisibilityRule;
  placeholder?: string;
  help_text?: string;
  options?: string[];
  constraints?: FieldConstraints;
  type_config?: FieldTypeConfig;
}

export interface FormGroupDefinition {
  group_id: string;
  title?: string;
  visible_when?: FormVisibilityRule;
}

export interface FormChildDefinition {
  relationship_id: string;
  title?: string;
  entity_id?: string;
  entity_fields: FieldDefinition[];
  fields: FormFieldDefinition[];
  min_rows: number;
  max_rows: number;
  default_rows: number;
  allow_add: boolean;
  allow_remove: boolean;
}

export interface FormDefinition {
  form_id: string;
  title?: string;
  entity_id: string;
  entity_code?: string;
  mode?: 'create' | 'edit';
  entity_fields: FieldDefinition[];
  field_permissions: Record<string, FieldPermissionLevel>;
  fields: FormFieldDefinition[];
  groups: FormGroupDefinition[];
  children: FormChildDefinition[];
}

export interface FormSubmitPayload {
  data: Record<string, unknown>;
  children?: Record<string, Array<Record<string, unknown>>>;
}

export interface FormSubmitContext {
  mode: 'create' | 'edit';
  entityId: string;
  entityCode: string;
  recordId?: string;
  expectedVersion?: number;
  ifMatch?: string;
}

export interface FormSubmitResult {
  record?: BusinessRecordResult;
}

export type FormSubmitOutcome =
  | { ok: true; record?: BusinessRecordResult }
  | { ok: false; reason: 'validation' | 'conflict' | 'precondition' | 'forbidden' | 'error'; error?: unknown };

export interface FormParseResult {
  ok: boolean;
  definition?: FormDefinition;
  diagnostics: Diagnostic[];
}

export type ChildRows = Record<string, Array<Record<string, unknown>>>;
