import type {
  ComponentManifest,
  Diagnostic,
  DiagnosticSeverity,
  UiDefinition,
} from '../../shared/contracts';
import type { DesignerPatch } from '../command-history/types';

export interface DiagnosticFix {
  label: string;
  description?: string;
  patches?: DesignerPatch[];
}

export interface DesignerDiagnostic extends Diagnostic {
  level: DiagnosticSeverity;
  nodeId?: string;
  propertyPath?: string;
  fix?: DiagnosticFix;
}

export interface ResolvedComponentLookup {
  manifest?: ComponentManifest;
  abi_version?: string;
}

export interface DesignerReferenceResolver {
  resolveQuery?: (queryId: string, version?: number) => boolean | undefined;
  resolveOperation?: (operationId: string, version?: number) => boolean | undefined;
  resolveEntity?: (entityId: string) => boolean | undefined;
  resolveExpression?: (expressionId: string, version?: number) => boolean | undefined;
  resolvePage?: (pageId: string) => boolean | undefined;
  resolveResource?: (resourceId: string, version?: number) => boolean | undefined;
  resolveComponent?: (
    componentId: string,
    version: string,
  ) => boolean | ResolvedComponentLookup | undefined;
}

export interface DesignerValidationOptions {
  resolver?: DesignerReferenceResolver;
  maxDepth?: number;
  source?: string;
  /** 是否附带设计质量检查（默认 true，仅产生 warning/info，不改变 valid 语义）。 */
  designQuality?: boolean;
  minTouchTarget?: number;
  maxFormFields?: number;
  maxTextLength?: number;
  theme?: string;
}

export interface DesignerValidationReport {
  valid: boolean;
  diagnostics: DesignerDiagnostic[];
  errorCount: number;
  warningCount: number;
  infoCount: number;
}

export interface ComponentReferenceRecord {
  pageId: string;
  componentId: string;
  version: string;
  viewId?: string;
  nodeId?: string;
  path: string;
  props?: Record<string, unknown>;
}

export interface DesignerValidationInput {
  document: UiDefinition;
  options?: DesignerValidationOptions;
}
