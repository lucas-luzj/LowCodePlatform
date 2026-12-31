import type { Diagnostic, UiDefinition } from '../contracts';
import { ApiError, createApiClient } from './api-client';
import type { ApiCallOptions, ApiClient, ApiClientConfig } from './api-client';

export interface UiDefinitionRecord {
  page_id: string;
  revision: number;
  status: string;
  schema_version: string;
  content: UiDefinition;
  content_hash: string;
  created_at: string;
  updated_at: string;
}

export interface UiDefinitionListItem {
  page_id: string;
  revision: number;
  status: string;
  updated_at: string;
}

export interface UiDefinitionSaveInput {
  base_revision: number;
  definition: UiDefinition;
}

export interface UiDefinitionValidationResponse {
  valid: boolean;
  diagnostics: Diagnostic[];
}

export interface UiDefinitionPreviewResponse {
  valid?: boolean;
  diagnostics?: Diagnostic[];
  preview: boolean;
  mock: boolean;
  page_id: string;
  revision: number;
  plan_version: string;
  definition: UiDefinition;
}

export interface PageInteractAuthorizationResponse {
  permitted: boolean;
  application_code: string;
  page_id: string;
  action: 'interact';
}

export interface UiDefinitionApiClientConfig {
  apiClient?: ApiClient;
  baseUrl?: string;
  fetchImpl?: typeof fetch;
  defaultTimeoutMs?: number;
  apiKey?: string;
  getApiKey?: () => string | null | undefined | Promise<string | null | undefined>;
  getBearerToken?: () => string | null | undefined | Promise<string | null | undefined>;
  activeDepartmentId?: string;
  getActiveDepartmentId?: () => string | null | undefined | Promise<string | null | undefined>;
  generateCorrelationId?: () => string;
}

export type UiDefinitionApiClientOptions = UiDefinitionApiClientConfig | ApiClient;

function isApiClient(value: UiDefinitionApiClientOptions): value is ApiClient {
  const candidate = value as Partial<ApiClient>;
  return (
    typeof candidate.request === 'function' &&
    typeof candidate.get === 'function' &&
    typeof candidate.put === 'function' &&
    typeof candidate.post === 'function'
  );
}

function resolveCurrentRevision(error: ApiError): number | undefined {
  if (error.currentRevision !== undefined) {
    return error.currentRevision;
  }
  const match = /current revision is (\d+)/i.exec(error.message);
  if (match?.[1]) {
    const parsed = Number.parseInt(match[1], 10);
    if (Number.isFinite(parsed)) {
      return parsed;
    }
  }
  return undefined;
}

/**
 * Typed API client for the management UI Definition endpoints (C0-05 / C6).
 * Reuses the shared ApiClient for auth headers, X-Correlation-Id, timeout and error envelope
 * parsing; it never touches the database or evaluates any definition content.
 */
export class UiDefinitionApiClient {
  private readonly client: ApiClient;

  constructor(options: UiDefinitionApiClientOptions) {
    if (isApiClient(options)) {
      this.client = options;
      return;
    }

    if (!options.baseUrl) {
      throw new Error('UiDefinitionApiClient requires either an ApiClient or a baseUrl.');
    }

    const apiKey = options.apiKey;
    const activeDepartmentId = options.activeDepartmentId;
    const config: ApiClientConfig = {
      baseUrl: options.baseUrl,
      fetchImpl: options.fetchImpl,
      defaultTimeoutMs: options.defaultTimeoutMs,
      getBearerToken: options.getBearerToken,
      getApiKey: options.getApiKey ?? (apiKey !== undefined ? () => apiKey : undefined),
      getActiveDepartmentId:
        options.getActiveDepartmentId ??
        (activeDepartmentId !== undefined ? () => activeDepartmentId : undefined),
      generateCorrelationId: options.generateCorrelationId,
    };
    this.client = createApiClient(config);
  }

  async get(
    applicationCode: string,
    pageId: string,
    options?: ApiCallOptions,
  ): Promise<UiDefinitionRecord> {
    return this.client.get<UiDefinitionRecord>(this.pagePath(applicationCode, pageId), options);
  }

  /**
   * Runtime surface read: business principals load the saved page definition from the runtime
   * endpoint (the management route stays platform-admin only). Used by RuntimePageHost.
   */
  async getRuntime(
    applicationCode: string,
    pageId: string,
    options?: ApiCallOptions,
  ): Promise<UiDefinitionRecord> {
    return this.client.get<UiDefinitionRecord>(
      `/api/v1/runtime/applications/${encodeURIComponent(applicationCode)}/ui-definitions/${encodeURIComponent(pageId)}`,
      options,
    );
  }

  /**
   * Checks the independent A3 page.interact permission before any operation is dispatched
   * from this page. This is intentionally evaluated for each user interaction rather than
   * inferred from page.read or from the Operation permission.
   */
  async authorizeInteract(
    applicationCode: string,
    pageId: string,
    options?: ApiCallOptions,
  ): Promise<PageInteractAuthorizationResponse> {
    return this.client.post<PageInteractAuthorizationResponse>(
      `/api/v1/runtime/applications/${encodeURIComponent(applicationCode)}/ui-definitions/${encodeURIComponent(pageId)}/interact/authorize`,
      {},
      options,
    );
  }

  async save(
    applicationCode: string,
    pageId: string,
    input: UiDefinitionSaveInput,
    options?: ApiCallOptions,
  ): Promise<UiDefinitionRecord> {
    try {
      return await this.client.put<UiDefinitionRecord>(
        this.pagePath(applicationCode, pageId),
        { base_revision: input.base_revision, definition: input.definition },
        options,
      );
    } catch (error) {
      if (error instanceof ApiError && (error.status === 409 || error.code === 'UI_REVISION_CONFLICT')) {
        const currentRevision = resolveCurrentRevision(error);
        if (error.code === 'UI_REVISION_CONFLICT' && error.currentRevision === currentRevision) {
          throw error;
        }
        throw new ApiError({
          code: 'UI_REVISION_CONFLICT',
          message: error.message,
          status: error.status,
          correlationId: error.correlationId,
          diagnostics: error.diagnostics,
          currentRevision,
          cause: error,
        });
      }
      throw error;
    }
  }

  async validate(
    applicationCode: string,
    pageId: string,
    definition: UiDefinition,
    options?: ApiCallOptions,
  ): Promise<UiDefinitionValidationResponse> {
    return this.client.post<UiDefinitionValidationResponse>(
      `${this.pagePath(applicationCode, pageId)}/validate`,
      { definition },
      options,
    );
  }

  async preview(
    applicationCode: string,
    pageId: string,
    definition: UiDefinition,
    options?: ApiCallOptions,
  ): Promise<UiDefinitionPreviewResponse> {
    return this.client.post<UiDefinitionPreviewResponse>(
      `${this.pagePath(applicationCode, pageId)}/preview`,
      { definition },
      options,
    );
  }

  async list(applicationCode: string, options?: ApiCallOptions): Promise<UiDefinitionListItem[]> {
    return this.client.get<UiDefinitionListItem[]>(
      `/api/v1/management/applications/${encodeURIComponent(applicationCode)}/ui-definitions`,
      options,
    );
  }

  private pagePath(applicationCode: string, pageId: string): string {
    return `/api/v1/management/applications/${encodeURIComponent(applicationCode)}/ui-definitions/${encodeURIComponent(pageId)}`;
  }
}
