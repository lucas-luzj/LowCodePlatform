import type { Diagnostic } from '../../shared/contracts';
import type {
  DisplayFormat,
  FieldDefinition,
  FieldPermissionLevel,
  ListRecord,
} from '../data-adapters';

export interface DetailFieldDefinition {
  field_id: string;
  label?: string;
  format?: DisplayFormat;
  group?: string;
  permission?: FieldPermissionLevel;
}

export interface DetailGroupDefinition {
  group_id: string;
  title?: string;
}

export interface DetailRelationshipView {
  relationship_id: string;
  alias?: string;
  mode: 'project' | 'exists';
  title?: string;
  fields?: DetailFieldDefinition[];
  field_permissions?: Record<string, FieldPermissionLevel>;
}

export interface DetailDefinition {
  detail_id: string;
  title?: string;
  entity_id: string;
  entity_fields: FieldDefinition[];
  field_permissions: Record<string, FieldPermissionLevel>;
  fields: DetailFieldDefinition[];
  groups: DetailGroupDefinition[];
  relationships: DetailRelationshipView[];
}

export interface DetailCallOptions {
  signal?: AbortSignal;
  timeoutMs?: number;
}

export interface DetailDataSource {
  load(definition: DetailDefinition, recordId: string, options?: DetailCallOptions): Promise<ListRecord | null>;
}

export interface DetailParseResult {
  ok: boolean;
  definition?: DetailDefinition;
  diagnostics: Diagnostic[];
}
