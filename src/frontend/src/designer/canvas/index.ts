export interface CanvasViewport {
  width: number;
  height: number;
  breakpoint: 'sm' | 'md' | 'lg' | 'xl';
  zoom: number;
}

export {
  NEW_NODE_DRAG_MIME,
  NODE_DRAG_MIME,
  dropExistingNodeOnCanvas,
  dropNewNodeOnCanvas,
  parseNewNodeSpec,
  readDragNewNodeSpec,
  readDragNodeId,
  resolveDropParentId,
  serializeNewNodeSpec,
} from './drop';

export { default as DesignCanvas } from './DesignCanvas.vue';
export { default as CanvasNode } from './CanvasNode.vue';
