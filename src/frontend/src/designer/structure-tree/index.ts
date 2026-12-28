export type { StructureTreeNode } from './tree';
export { buildStructureTree, findStructureTreeNode } from './tree';

export {
  addDefaultChild,
  addNodeToParent,
  addViewToTree,
  createUniqueViewId,
  duplicateNodeInTree,
  moveNodeDown,
  moveNodeInTree,
  moveNodeUp,
  removeNodeFromTree,
  resolveDefaultParentId,
} from './actions';

export { default as StructureTree } from './StructureTree.vue';
