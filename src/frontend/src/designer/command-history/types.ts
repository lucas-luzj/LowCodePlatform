import type {
  ContextDefinition,
  Diagnostic,
  InteractionDefinition,
  LayoutNode,
  NavigationMeta,
  PresentationDefinition,
  RouteDefinition,
  ViewDefinition,
} from '../../shared/contracts';

export interface DesignerPatch {
  op: 'add' | 'remove' | 'replace';
  path: string;
  value?: unknown;
}

export interface AddNodePayload {
  parentId: string;
  node: LayoutNode;
  index?: number;
}

export interface RemoveNodePayload {
  nodeId: string;
}

export interface MoveNodePayload {
  nodeId: string;
  targetParentId?: string;
  parentId?: string;
  index?: number;
}

export interface DuplicateNodePayload {
  nodeId: string;
}

export interface UpdateNodePropsPayload {
  nodeId: string;
  props: Record<string, unknown>;
}

export interface UpdateLayoutPropsPayload {
  nodeId: string;
  props: Record<string, unknown>;
}

export interface PagePropsUpdate {
  title?: string;
  description?: string;
  route?: RouteDefinition;
  navigation?: NavigationMeta;
  presentation?: PresentationDefinition;
  context?: ContextDefinition;
  application_id?: string;
}

export interface UpdatePagePropsPayload {
  props: PagePropsUpdate;
}

export interface ViewPropsUpdate {
  title?: string;
  description?: string;
  data_source?: ViewDefinition['data_source'];
  context?: ContextDefinition;
}

export interface UpdateViewPropsPayload {
  viewId: string;
  props: ViewPropsUpdate;
}

export interface AddViewPayload {
  view: ViewDefinition;
}

export interface RemoveViewPayload {
  viewId: string;
}

export interface AddInteractionPayload {
  interaction: InteractionDefinition;
}

export interface UpdateInteractionPayload {
  interactionId: string;
  interaction: InteractionDefinition;
}

export interface RemoveInteractionPayload {
  interactionId: string;
}

export interface DesignerCommandBase {
  commandId: string;
  timestamp?: number;
  label?: string;
}

export type DesignerCommand =
  | (DesignerCommandBase & { kind: 'AddNode'; payload: AddNodePayload })
  | (DesignerCommandBase & { kind: 'RemoveNode'; payload: RemoveNodePayload })
  | (DesignerCommandBase & { kind: 'MoveNode'; payload: MoveNodePayload })
  | (DesignerCommandBase & { kind: 'DuplicateNode'; payload: DuplicateNodePayload })
  | (DesignerCommandBase & { kind: 'UpdateNodeProps'; payload: UpdateNodePropsPayload })
  | (DesignerCommandBase & { kind: 'UpdateLayoutProps'; payload: UpdateLayoutPropsPayload })
  | (DesignerCommandBase & { kind: 'UpdatePageProps'; payload: UpdatePagePropsPayload })
  | (DesignerCommandBase & { kind: 'UpdateViewProps'; payload: UpdateViewPropsPayload })
  | (DesignerCommandBase & { kind: 'AddView'; payload: AddViewPayload })
  | (DesignerCommandBase & { kind: 'RemoveView'; payload: RemoveViewPayload })
  | (DesignerCommandBase & { kind: 'AddInteraction'; payload: AddInteractionPayload })
  | (DesignerCommandBase & { kind: 'UpdateInteraction'; payload: UpdateInteractionPayload })
  | (DesignerCommandBase & { kind: 'RemoveInteraction'; payload: RemoveInteractionPayload });

export type DesignerCommandKind = DesignerCommand['kind'];

export interface CommandPlanSuccess {
  ok: true;
  patches: DesignerPatch[];
  inversePatches: DesignerPatch[];
  selectNodeId?: string;
}

export interface CommandPlanFailure {
  ok: false;
  diagnostics: Diagnostic[];
}

export type CommandPlan = CommandPlanSuccess | CommandPlanFailure;

export interface CommandExecutionResult {
  ok: boolean;
  patches?: DesignerPatch[];
  diagnostics?: Diagnostic[];
  command?: DesignerCommand;
}

export interface HistoryEntry {
  command: DesignerCommand;
  patches: DesignerPatch[];
  inversePatches: DesignerPatch[];
  label: string;
}

export interface CommandHistoryState {
  undoStack: HistoryEntry[];
  redoStack: HistoryEntry[];
  limit: number;
}
