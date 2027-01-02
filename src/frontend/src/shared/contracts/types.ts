/**
 * form9 UI 契约 TypeScript 类型，与 definitions/schemas/ui/*.schema.json 对齐（Contract 1.0.0）。
 * 这些类型只描述受限的、可序列化的声明式结构，不包含任何可执行源码。
 */

export const UI_SCHEMA_VERSION = '1.0.0';
export const RENDER_PLAN_VERSION = '1.0.0';
export const SUPPORTED_RUNTIME_ABI = '1.0';

export type Scalar = string | number | boolean | null;

export type DiagnosticSeverity = 'error' | 'warning' | 'info';

export interface Diagnostic {
  severity: DiagnosticSeverity;
  code: string;
  message: string;
  path?: string;
  source?: string;
  related_ref?: string;
}

export interface ValidationResult {
  valid: boolean;
  diagnostics: Diagnostic[];
}

/* ------------------------------------------------------------------ */
/* UI Definition                                                       */
/* ------------------------------------------------------------------ */

export interface RouteDefinition {
  path: string;
  name?: string;
}

export interface NavigationMeta {
  label?: string;
  icon?: string;
  group?: string;
  order?: number;
  hidden?: boolean;
  parent_page_id?: string;
}

export type ContextSource =
  | 'current_user'
  | 'current_department'
  | 'page'
  | 'route'
  | 'view'
  | 'record'
  | 'selection'
  | 'form_state';

export interface ContextSlot {
  name: string;
  source: ContextSource;
  path?: string;
  required?: boolean;
}

export interface ContextDefinition {
  slots: ContextSlot[];
}

export interface ConditionRef {
  expression_id: string;
  expression_version?: number;
  arguments?: Record<string, string>;
}

export interface ParameterMapping {
  name: string;
  source: 'context' | 'literal';
  path?: string;
  value?: Scalar;
}

export interface BqmQuerySource {
  type: 'bqm_query';
  query_id: string;
  query_version: number;
}

export interface ReadonlyResourceSource {
  type: 'readonly_resource';
  resource_id: string;
  resource_version?: number;
}

export type DataSourceRef = BqmQuerySource | ReadonlyResourceSource;

export interface DataBinding {
  binding_id: string;
  source: DataSourceRef;
  parameters?: ParameterMapping[];
  pagination?: {
    mode: 'offset' | 'cursor';
    page_size: number;
  };
  sort?: Array<{
    field_id: string;
    direction: 'asc' | 'desc';
  }>;
  selection?: {
    mode: 'none' | 'single' | 'multiple';
  };
}

export interface ResponsiveOverride {
  breakpoint: 'sm' | 'md' | 'lg' | 'xl';
  hidden?: boolean;
  props?: Record<string, unknown>;
}

export interface StackProps {
  direction?: 'vertical' | 'horizontal';
  gap?: number;
  padding?: number;
  align?: 'start' | 'center' | 'end' | 'stretch';
  justify?: 'start' | 'center' | 'end' | 'between' | 'around';
  wrap?: boolean;
}

export interface GridProps {
  columns?: number;
  gap?: number;
  row_gap?: number;
  padding?: number;
  align?: 'start' | 'center' | 'end' | 'stretch';
  min_column_width?: number;
}

export interface FlexProps {
  direction?: 'row' | 'column' | 'row-reverse' | 'column-reverse';
  wrap?: 'nowrap' | 'wrap' | 'wrap-reverse';
  justify?: 'start' | 'center' | 'end' | 'between' | 'around' | 'evenly';
  align?: 'start' | 'center' | 'end' | 'stretch' | 'baseline';
  gap?: number;
  padding?: number;
  grow?: number;
  shrink?: number;
  basis?: string;
}

interface LayoutNodeBase {
  id?: string;
  responsive?: ResponsiveOverride[];
  visible_when?: ConditionRef;
}

export interface StackLayoutNode extends LayoutNodeBase {
  type: 'stack';
  props?: StackProps;
  children: LayoutNode[];
}

export interface GridLayoutNode extends LayoutNodeBase {
  type: 'grid';
  props?: GridProps;
  children: LayoutNode[];
}

export interface FlexLayoutNode extends LayoutNodeBase {
  type: 'flex';
  props?: FlexProps;
  children: LayoutNode[];
}

export interface ComponentReference {
  component_id: string;
  version: string;
  props?: Record<string, unknown>;
  children?: LayoutNode[];
}

export interface ComponentLayoutNode extends LayoutNodeBase {
  type: 'component';
  component: ComponentReference;
}

export type LayoutNode = StackLayoutNode | GridLayoutNode | FlexLayoutNode | ComponentLayoutNode;

export interface ViewDefinition {
  view_id: string;
  title?: string;
  description?: string;
  data_source?: DataBinding;
  context?: ContextDefinition;
  layout: LayoutNode;
}

export type InputMappingSource = 'context' | 'literal' | 'form_value' | 'selection';

export interface InputMappingEntry {
  target: string;
  source: InputMappingSource;
  path?: string;
  value?: Scalar;
}

export interface NavigationTarget {
  mode: 'push' | 'replace' | 'back' | 'dialog';
  page_id?: string;
  route_path?: string;
  view_id?: string;
  params?: Record<
    string,
    {
      source: 'context' | 'literal';
      path?: string;
      value?: Scalar;
    }
  >;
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

export interface PresentationAction {
  type: 'presentation';
  operation: 'show_dialog' | 'hide_dialog' | 'show_toast' | 'refresh_view' | 'set_visibility';
  target?: string;
  message?: string;
  tone?: 'info' | 'success' | 'warning' | 'error';
}

export interface CompositionAction {
  type: 'composition';
  steps: Action[];
}

export type Action =
  | NavigationAction
  | SelectionAction
  | InputAction
  | CommandAction
  | PresentationAction
  | CompositionAction;

export type ActionType = Action['type'];

export interface FeedbackMessage {
  title?: string;
  message?: string;
  tone?: 'info' | 'success' | 'warning' | 'error';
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

export interface ResultHandling {
  success?: ResultBranch;
  rejected?: ResultBranch;
  failed?: ResultBranch;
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

export interface InteractionTrigger {
  type:
    | 'click'
    | 'submit'
    | 'change'
    | 'blur'
    | 'load'
    | 'selection_change'
    | 'row_action'
    | 'key';
  source_node_id?: string;
  event_key?: string;
}

export interface InteractionDefinition {
  interaction_id: string;
  description?: string;
  trigger: InteractionTrigger;
  condition?: ConditionRef;
  context?: ContextDefinition;
  input_mapping?: InputMappingEntry[];
  action: Action;
  result_handling?: ResultHandling;
  navigation?: NavigationAction;
  feedback?: FeedbackDefinition;
  error_handling?: ErrorHandlingRule[];
  permission_requirements?: PermissionRequirement[];
}

export interface DisplayRule {
  rule_id: string;
  condition: ConditionRef;
  target: string;
  effect: 'show' | 'hide' | 'enable' | 'disable' | 'require' | 'readonly';
}

export interface PresentationDefinition {
  theme?: string;
  density?: 'compact' | 'comfortable' | 'spacious';
  display_rules?: DisplayRule[];
}

export interface UiDefinition {
  schema_version: typeof UI_SCHEMA_VERSION;
  application_id?: string;
  page_id: string;
  title: string;
  description?: string;
  version: number;
  route: RouteDefinition;
  navigation?: NavigationMeta;
  views: ViewDefinition[];
  layout: LayoutNode;
  interactions?: InteractionDefinition[];
  presentation?: PresentationDefinition;
  context?: ContextDefinition;
}

/* ------------------------------------------------------------------ */
/* Render Plan                                                         */
/* ------------------------------------------------------------------ */

export interface ResolvedComponentRef {
  registry_key: string;
  component_id: string;
  version: string;
  abi_version: string;
  package_hash: string;
  props_schema_hash?: string;
}

export interface ResolvedBinding {
  binding_id: string;
  kind: 'bqm_query' | 'readonly_resource';
  query_id?: string;
  query_version?: number;
  resource_id?: string;
  resource_version?: number;
  parameters?: ParameterMapping[];
  pagination?: {
    mode: 'offset' | 'cursor';
    page_size: number;
  };
  sort?: Array<{
    field_id: string;
    direction: 'asc' | 'desc';
  }>;
  selection?: {
    mode: 'none' | 'single' | 'multiple';
  };
}

export interface RenderPlan {
  plan_version: typeof RENDER_PLAN_VERSION;
  page_id: string;
  page_title?: string;
  revision: number;
  source?: {
    definition_version?: number;
    content_hash?: string;
  };
  root_layout: LayoutNode;
  components: ResolvedComponentRef[];
  bindings: ResolvedBinding[];
  interactions: InteractionDefinition[];
  display_rules?: DisplayRule[];
  diagnostics: Diagnostic[];
}

/* ------------------------------------------------------------------ */
/* Component Manifest & ABI                                            */
/* ------------------------------------------------------------------ */

export interface ComponentAuthor {
  name: string;
  organization?: string;
  contact?: string;
}

export interface ComponentSignature {
  algorithm: 'ed25519' | 'ecdsa-p256-sha256' | 'rsa-pss-sha256';
  key_id: string;
  value: string;
}

export type ComponentPermission =
  | 'render'
  | 'input'
  | 'focus'
  | 'clipboard_read'
  | 'clipboard_write'
  | 'download'
  | 'drag';

export type ComponentCapability =
  | 'container'
  | 'display'
  | 'input'
  | 'selection'
  | 'date'
  | 'overlay'
  | 'tabs'
  | 'data_display'
  | 'data_list'
  | 'pagination'
  | 'state'
  | 'picker'
  | 'tag'
  | 'money'
  | 'attachment'
  | 'navigation'
  | 'feedback';

export interface NetworkAccess {
  allowed: boolean;
  endpoints?: string[];
}

export interface DataBindingCapability {
  supported_kinds: Array<'bqm_query' | 'readonly_resource'>;
  max_bindings?: number;
}

export type PropTypeKind =
  | 'string'
  | 'number'
  | 'integer'
  | 'boolean'
  | 'enum'
  | 'array'
  | 'object'
  | 'union';

export type PropFormat =
  | 'plain_text'
  | 'multiline_text'
  | 'date'
  | 'date_time'
  | 'time'
  | 'decimal'
  | 'money'
  | 'uri'
  | 'identifier';

export interface PropTypeDefinition {
  type: PropTypeKind;
  description?: string;
  nullable?: boolean;
  enum?: Scalar[];
  items?: PropTypeDefinition;
  properties?: Record<string, PropTypeDefinition>;
  required?: string[];
  any_of?: PropTypeDefinition[];
  format?: PropFormat;
  minimum?: number;
  maximum?: number;
  min_length?: number;
  max_length?: number;
  pattern?: string;
  default?: Scalar;
}

export interface PropsSchema {
  type: 'object';
  description?: string;
  properties: Record<string, PropTypeDefinition>;
  required?: string[];
}

export interface ComponentManifest {
  component_id: string;
  version: string;
  description?: string;
  author: ComponentAuthor;
  package_hash: string;
  signature: ComponentSignature;
  permissions: ComponentPermission[];
  capabilities: ComponentCapability[];
  network_access: NetworkAccess;
  data_bindings: DataBindingCapability;
  supported_runtime_abi: string;
  props_schema: PropsSchema;
}

export interface ComponentAbi {
  abi_version: typeof SUPPORTED_RUNTIME_ABI;
  description?: string;
  prop_types: Record<string, PropTypeDefinition>;
  limits?: {
    max_props?: number;
    max_prop_depth?: number;
    max_children?: number;
  };
}
