import type { Diagnostic } from '../../shared/contracts';

/**
 * C3 Interaction Runtime 类型定义。
 * 所有结构均为受限、可序列化的声明式数据，不包含任何可执行源码。
 */

export type InteractionTriggerType =
  | 'click'
  | 'submit'
  | 'change'
  | 'blur'
  | 'load'
  | 'init'
  | 'selection_change'
  | 'row_action'
  | 'key';

export interface InteractionTrigger {
  type: InteractionTriggerType;
  source_node_id?: string;
  event_key?: string;
}

export type InteractionScalar = string | number | boolean | null;

export type ConditionOperator = 'eq' | 'ne' | 'gt' | 'gte' | 'lt' | 'lte' | 'and' | 'or' | 'not' | 'in' | 'contains';

export interface ConditionAst {
  operator: ConditionOperator;
  arguments: ConditionOperand[];
}

export type ConditionOperand =
  | ConditionAst
  | { kind: 'context'; path: string }
  | { kind: 'literal'; value: InteractionScalar };

export interface ConditionRef {
  expression_id: string;
  expression_version?: number;
  arguments?: Record<string, string>;
}

export type InteractionCondition = ConditionAst | ConditionRef;

export interface ContextSlot {
  name: string;
  source:
    | 'current_user'
    | 'current_department'
    | 'page'
    | 'route'
    | 'view'
    | 'record'
    | 'selection'
    | 'form_state'
    | 'user'
    | 'department'
    | 'form';
  path?: string;
  required?: boolean;
}

export interface ContextDefinition {
  slots: ContextSlot[];
}

export interface InputMappingEntry {
  target: string;
  source: 'context' | 'literal' | 'form_value' | 'selection';
  path?: string;
  value?: InteractionScalar;
}

export interface NavigationParamSource {
  source: 'context' | 'literal';
  path?: string;
  value?: InteractionScalar;
}

export interface NavigationTarget {
  mode: 'push' | 'replace' | 'back' | 'dialog';
  page_id?: string;
  route_path?: string;
  view_id?: string;
  params?: Record<string, NavigationParamSource>;
}

export interface NavigationAction {
  type: 'navigation';
  target: NavigationTarget;
}

export interface SelectionAction {
  type: 'selection';
  operation: 'set' | 'clear' | 'toggle' | 'replace';
  target?: string;
  path?: string;
}

export interface InputAction {
  type: 'input';
  operation: 'set_value' | 'reset' | 'validate';
  target: string;
  path?: string;
}

export interface CommandBinding {
  operation_id: string;
  operation_version: number;
  target?: {
    entity_id?: string;
    record_path?: string;
  };
  idempotency?: {
    mode?: 'auto' | 'provided';
    key_path?: string;
    required?: boolean;
  };
  timeout_ms?: number;
}

export interface CommandAction {
  type: 'command';
  command: CommandBinding;
}

export type PresentationOperation =
  | 'show_dialog'
  | 'hide_dialog'
  | 'show_toast'
  | 'show_alert'
  | 'refresh_view'
  | 'set_visibility';

export type FeedbackTone = 'info' | 'success' | 'warning' | 'error';

export interface PresentationAction {
  type: 'presentation';
  operation: PresentationOperation;
  target?: string;
  message?: string;
  tone?: FeedbackTone;
}

export interface CompositionAction {
  type: 'composition';
  steps: InteractionAction[];
}

export type InteractionAction =
  | NavigationAction
  | SelectionAction
  | InputAction
  | CommandAction
  | PresentationAction
  | CompositionAction;

export type InteractionActionType = InteractionAction['type'];

export interface FeedbackMessage {
  title?: string;
  message?: string;
  tone?: FeedbackTone;
  confirm_label?: string;
  cancel_label?: string;
}

export interface FeedbackDefinition {
  confirm?: FeedbackMessage;
  loading?: FeedbackMessage;
  success?: FeedbackMessage;
  warning?: FeedbackMessage;
  error?: FeedbackMessage;
}

export interface ResultBranch {
  feedback?: FeedbackDefinition;
  navigation?: NavigationAction;
  refresh_bindings?: string[];
  close_dialog?: boolean;
  message?: string;
}

export interface InteractionResultHandling {
  succeeded?: ResultBranch;
  success?: ResultBranch;
  rejected?: ResultBranch;
  failed?: ResultBranch;
  in_progress?: ResultBranch;
  outcome_unknown?: ResultBranch;
}

export interface ErrorHandlingRule {
  error_code: string;
  mode: 'inline' | 'toast' | 'dialog' | 'field';
  message?: string;
  field_path?: string;
}

export interface PermissionRequirement {
  capability: string;
  resource?: string;
  description?: string;
}

export interface InteractionDefinition {
  interaction_id: string;
  description?: string;
  trigger: InteractionTrigger;
  condition?: InteractionCondition;
  context?: ContextDefinition;
  input_mapping?: InputMappingEntry[];
  action: InteractionAction;
  result_handling?: InteractionResultHandling;
  navigation?: NavigationAction;
  feedback?: FeedbackDefinition;
  error_handling?: ErrorHandlingRule[];
  permission_requirements?: PermissionRequirement[];
}

export interface InteractionParseResult {
  ok: boolean;
  interaction?: InteractionDefinition;
  diagnostics: Diagnostic[];
}

/**
 * 交互运行时上下文：仅允许读取以下白名单根键。
 */
export interface InteractionContext {
  page?: Record<string, unknown>;
  record?: Record<string, unknown>;
  selection?: Record<string, unknown>;
  form?: Record<string, unknown>;
  user?: Record<string, unknown>;
  department?: Record<string, unknown>;
}

export const ALLOWED_CONTEXT_ROOTS: readonly string[] = [
  'page',
  'record',
  'selection',
  'form',
  'user',
  'department',
];

export const FORBIDDEN_PATH_SEGMENTS: readonly string[] = [
  '__proto__',
  'constructor',
  'prototype',
  'window',
  'globalThis',
  'process',
  'document',
  'eval',
  'Function',
  'require',
  'import',
  'module',
  'exports',
  'self',
  'top',
  'parent',
  'frames',
  'console',
  'fetch',
  'XMLHttpRequest',
  'localStorage',
  'sessionStorage',
  'location',
  'navigator',
  'history',
  'alert',
];

export type InteractionOutcomeStatus =
  | 'Succeeded'
  | 'Rejected'
  | 'Failed'
  | 'OutcomeUnknown'
  | 'InProgress';

export type OperationFailureKind =
  | 'unauthorized'
  | 'forbidden'
  | 'not_found'
  | 'conflict'
  | 'validation'
  | 'unprocessable'
  | 'server'
  | 'client'
  | 'timeout'
  | 'network'
  | 'aborted'
  | 'invalid_response'
  | 'unexpected';

export interface OperationExecutionError {
  code: string;
  message: string;
  details?: unknown;
}

export interface OperationExecutionOutcome {
  status: InteractionOutcomeStatus;
  operation_id: string;
  operation_version?: number;
  execution_id?: string;
  output?: unknown;
  error?: OperationExecutionError;
  correlation_id: string;
  idempotency_key?: string;
  idempotency_replayed?: boolean;
  http_status?: number;
  failure_kind?: OperationFailureKind;
  audit_id?: string;
  events?: unknown[];
  completed_at?: string;
  reason?: string;
}

export type InteractionExecutionStatus =
  | 'succeeded'
  | 'rejected'
  | 'failed'
  | 'outcome_unknown'
  | 'in_progress'
  | 'skipped'
  | 'invalid';

export interface InteractionFeedbackState {
  kind: 'success' | 'warning' | 'error' | 'info';
  tone: FeedbackTone;
  title?: string;
  message: string;
  mode?: 'inline' | 'toast' | 'dialog' | 'field';
  error_code?: string;
  correlation_id?: string;
  field_path?: string;
  recoverable?: boolean;
}

export interface ResolvedNavigationRequest {
  mode: NavigationTarget['mode'];
  page_id?: string;
  route_path?: string;
  view_id?: string;
  params: Record<string, unknown>;
}

export interface SelectionChange {
  operation: SelectionAction['operation'];
  target: string;
  value: unknown;
  previous: unknown;
}

export interface InputChange {
  operation: InputAction['operation'];
  target: string;
  value: unknown;
  previous: unknown;
}

export interface PresentationUpdate {
  operation: PresentationOperation;
  target?: string;
  message?: string;
  tone?: FeedbackTone;
}

export interface PresentationState {
  toast: { message: string; tone: FeedbackTone; target?: string } | null;
  dialog: { message: string; tone: FeedbackTone; target?: string } | null;
  alert: { message: string; tone: FeedbackTone; target?: string } | null;
  visibility: Record<string, boolean>;
  refreshed: string[];
}

export interface InteractionExecutionResult {
  interaction_id: string;
  status: InteractionExecutionStatus;
  outcome?: OperationExecutionOutcome;
  feedback?: InteractionFeedbackState;
  navigation?: ResolvedNavigationRequest;
  navigation_error?: string;
  selection?: SelectionChange;
  input_change?: InputChange;
  presentation?: PresentationUpdate[];
  refresh_bindings?: string[];
  close_dialog?: boolean;
  correlation_id?: string;
  error_code?: string;
  message?: string;
  diagnostics?: Diagnostic[];
  idempotency_key?: string;
  deduplicated?: boolean;
  reconcile_available?: boolean;
}

export interface ReconcileRequest {
  interaction_id: string;
  operation_id: string;
  operation_version?: number;
  idempotency_key?: string;
  correlation_id?: string;
  execution_id?: string;
  context: InteractionContext;
}

export interface ReconcileResult {
  status: InteractionOutcomeStatus | 'NotFound';
  output?: unknown;
  error?: OperationExecutionError;
  correlation_id?: string;
  execution_id?: string;
  idempotency_replayed?: boolean;
  message?: string;
}

export type InteractionStatusChecker = (
  request: ReconcileRequest,
) => Promise<ReconcileResult | OperationExecutionOutcome> | ReconcileResult | OperationExecutionOutcome;

export interface InteractionInvokeOptions {
  trigger_type?: string;
  event_key?: string;
  signal?: AbortSignal;
  correlationId?: string;
}

export interface NavigationHandler {
  allowed_page_ids?: string[];
  allowed_route_paths?: string[];
  navigate: (request: ResolvedNavigationRequest) => void | Promise<void>;
}

export interface SelectionHandler {
  update: (change: SelectionChange) => void | Promise<void>;
}

export interface InputHandler {
  apply: (change: InputChange) => void | Promise<void>;
}

export interface PresentationHandler {
  apply: (update: PresentationUpdate, state: PresentationState) => void | Promise<void>;
}

export interface InteractionErrorInit {
  code: string;
  message: string;
  path?: string;
}

export class InteractionError extends Error {
  readonly code: string;
  readonly path: string;

  constructor(init: InteractionErrorInit) {
    super(init.message);
    this.name = 'InteractionError';
    this.code = init.code;
    this.path = init.path ?? '';
  }
}

export function createInteractionDiagnostic(code: string, message: string, path: string): Diagnostic {
  return { severity: 'error', code, message, path, source: 'interaction-runtime' };
}
