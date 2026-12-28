import type { ConditionRef, Diagnostic } from '../../shared/contracts';
import type { BqmFilterOperator, BqmRelationshipSpec, BqmSortSpec } from '../data-adapters';
import type { FieldDefinition, FieldPermissionLevel } from '../data-adapters';

export type ListColumnWidthStrategy = 'auto' | 'fixed' | 'fill' | 'min';

export interface ListColumnWidth {
  strategy: ListColumnWidthStrategy;
  value?: number;
}

export type ListFormat = 'plain' | 'date' | 'datetime' | 'decimal' | 'money' | 'boolean' | 'enum' | 'reference';

export interface ListColumnDefinition {
  field_id: string;
  title?: string;
  width?: ListColumnWidth;
  format?: ListFormat;
  sortable?: boolean;
}

export interface ListFilterDefinition {
  field_id: string;
  label?: string;
  operators?: BqmFilterOperator[];
  default_operator?: BqmFilterOperator;
}

export interface ListPaginationDefinition {
  mode: 'offset' | 'cursor';
  page_size: number;
}

export type ListViewMode = 'table' | 'card';

export interface ListRowActionOperation {
  operation_id: string;
  operation_version: number;
}

export interface ListRowActionDefinition {
  action_id: string;
  label: string;
  interaction_id?: string;
  operation?: ListRowActionOperation;
  visible_when?: ConditionRef;
}

export interface ListCardConfig {
  title_field?: string;
  subtitle_field?: string;
}

export interface ListQueryRef {
  query_id: string;
  query_version?: number;
}

export interface ListDefinition {
  list_id: string;
  title?: string;
  entity_id: string;
  query?: ListQueryRef;
  entity_fields: FieldDefinition[];
  field_permissions: Record<string, FieldPermissionLevel>;
  columns: ListColumnDefinition[];
  filters: ListFilterDefinition[];
  sort: BqmSortSpec[];
  pagination: ListPaginationDefinition;
  view_modes: ListViewMode[];
  default_view_mode: ListViewMode;
  card?: ListCardConfig;
  row_actions: ListRowActionDefinition[];
  relationships?: BqmRelationshipSpec[];
}

export interface ListFilterState {
  field_id: string;
  operator: BqmFilterOperator;
  value?: unknown;
  values?: unknown[];
}

export interface ListState {
  page?: number;
  page_size?: number;
  cursor?: string | null;
  sort?: BqmSortSpec[];
  filters?: ListFilterState[];
}

export interface ListParseResult {
  ok: boolean;
  definition?: ListDefinition;
  diagnostics: Diagnostic[];
}
