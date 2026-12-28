export interface PropertyPanelModel {
  targetNodeId: string | null;
  schemaRef: string | null;
  readOnly: boolean;
}

export {
  ADVANCED_PROP_NAMES,
  LAYOUT_PROP_SCHEMAS,
  PROP_LABELS,
} from './schemas';

export { default as PropertyPanel } from './PropertyPanel.vue';
