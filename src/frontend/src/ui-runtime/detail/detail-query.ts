import type {
  BqmProjectionItem,
  BqmQueryAdapter,
  BqmQueryRequest,
  BqmRelationshipSpec,
  ListRecord,
} from '../data-adapters';
import type {
  DetailCallOptions,
  DetailDataSource,
  DetailDefinition,
  DetailFieldDefinition,
  DetailRelationshipView,
} from './types';
import {
  createClientValidationError,
  toListRecord,
} from '../data-adapters';
import {
  isReadableDetailPermission,
  resolveDetailFieldPermission,
  resolveRelationFieldPermission,
  visibleDetailFields,
} from './detail-definition';

export function buildDetailQuery(definition: DetailDefinition, recordId: string): BqmQueryRequest {
  if (typeof recordId !== 'string' || recordId.trim().length === 0) {
    throw createClientValidationError('DETAIL_RECORD_ID_REQUIRED', '详情查询需要 recordId');
  }
  const projection: BqmProjectionItem[] = [];
  const seen = new Set<string>();
  for (const field of visibleDetailFields(definition)) {
    if (!seen.has(field.field_id)) {
      seen.add(field.field_id);
      projection.push({ field_id: field.field_id });
    }
  }
  if (projection.length === 0) {
    throw createClientValidationError('DETAIL_NO_READABLE_FIELDS', '详情视图没有可读字段');
  }
  const relationships: BqmRelationshipSpec[] = [];
  for (const view of definition.relationships) {
    const alias = view.alias ?? view.relationship_id;
    if (view.mode === 'exists') {
      relationships.push({
        relationship_id: view.relationship_id,
        alias,
        mode: 'exists',
      });
      continue;
    }
    const spec: BqmRelationshipSpec = {
      relationship_id: view.relationship_id,
      alias,
      mode: 'project',
    };
    if (view.fields && view.fields.length > 0) {
      const relationProjection: BqmProjectionItem[] = [];
      for (const field of view.fields) {
        if (!isReadableDetailPermission(resolveRelationFieldPermission(view, field))) {
          continue;
        }
        relationProjection.push({ field_id: field.field_id });
      }
      if (relationProjection.length === 0) {
        continue;
      }
      spec.projection = relationProjection;
    }
    relationships.push(spec);
  }
  const request: BqmQueryRequest = {
    source: { entity_id: definition.entity_id },
    projection,
    filter: {
      operator: 'and',
      conditions: [{ field_id: 'id', operator: 'eq', value: recordId }],
    },
    pagination: { mode: 'offset', page: 1, page_size: 1 },
  };
  if (relationships.length > 0) {
    request.relationships = relationships;
  }
  return request;
}

export class HttpDetailDataSource implements DetailDataSource {
  private readonly adapter: BqmQueryAdapter;

  constructor(adapter: BqmQueryAdapter) {
    this.adapter = adapter;
  }

  async load(definition: DetailDefinition, recordId: string, options: DetailCallOptions = {}): Promise<ListRecord | null> {
    const request = buildDetailQuery(definition, recordId);
    const page = await this.adapter.query(request, options);
    const row = page.items[0];
    return row ? toListRecord(row) : null;
  }
}

export function readableRelationFields(view: DetailRelationshipView): DetailFieldDefinition[] {
  return (view.fields ?? []).filter((field) =>
    isReadableDetailPermission(resolveRelationFieldPermission(view, field)),
  );
}

export function detailFieldLabel(definition: DetailDefinition, field: DetailFieldDefinition): string {
  if (field.label && field.label.length > 0) {
    return field.label;
  }
  const catalog = definition.entity_fields.find((item) => item.field_id === field.field_id);
  if (catalog?.name && catalog.name.trim().length > 0) {
    return catalog.name;
  }
  return field.field_id;
}

export function detailFieldPermission(definition: DetailDefinition, field: DetailFieldDefinition): string {
  return resolveDetailFieldPermission(definition, field);
}
