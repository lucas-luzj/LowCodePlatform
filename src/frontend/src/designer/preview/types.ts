import type { RenderPlan } from '../../shared/contracts';

export interface PreviewMockEntry {
  kind: 'command' | 'navigation' | 'action';
  interactionId: string;
  message: string;
  status: 'simulated';
  operationId?: string;
  operationVersion?: number;
  pageId?: string;
  nodeId?: string;
  feedback?: string;
}

export interface DesignerPreviewState {
  plan: RenderPlan | null;
  mockMode: boolean;
  lastCompiledRevision: number | null;
}

export type PreviewViewport = 'pc' | 'mobile';
