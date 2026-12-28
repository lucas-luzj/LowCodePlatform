export type {
  DesignerDocument,
  DesignerNodeInfo,
  DesignerNodeKind,
  NodeLocation,
  TargetContainer,
} from './document-utils';
export {
  PAGE_NODE_ID,
  canContainLayoutNode,
  collectDesignerNodes,
  collectNodeIds,
  cloneNodeWithNewIds,
  createBlankDocument,
  createViewDefinition,
  deepClone,
  findInteractionIndex,
  generateUniqueNodeId,
  getActiveView,
  getChildNodeIds,
  getNodeInfo,
  getParentNodeId,
  isDescendantNode,
  isRecord,
  isViewNodeId,
  locateLayoutNode,
  normalizeDocument,
  resolveTargetContainer,
  viewIdFromNodeId,
  viewNodeId,
} from './document-utils';

export {
  createComponentNode,
  createDefaultComponentProps,
  createLayoutNode,
  createNodeFromSpec,
  defaultLayoutProps,
} from './node-factory';
export type { LayoutContainerType, PaletteNodeSpec } from './node-factory';

export { createDesignerState, createDesignerStore, DesignerStore } from './store';
export type {
  DesignerMode,
  DesignerState,
  DesignerStateListener,
  DesignerStoreOptions,
  SaveConflict,
  SaveError,
  SaveFn,
  SaveFnResponse,
  SaveOutcome,
} from './store';

export { compileToRenderPlan } from './compile';
export type {
  CompileRenderPlanFailure,
  CompileRenderPlanSuccess,
  CompileRenderPlanResult,
  CompileToRenderPlanOptions,
} from './compile';

export { default as DesignerWorkbench } from './DesignerWorkbench.vue';
