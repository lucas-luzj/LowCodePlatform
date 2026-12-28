export type {
  ComponentReferenceRecord,
  DesignerDiagnostic,
  DesignerReferenceResolver,
  DesignerValidationInput,
  DesignerValidationOptions,
  DesignerValidationReport,
  DiagnosticFix,
  ResolvedComponentLookup,
} from './types';

export { layoutNodeIds, layoutNodeType, validateDesignerDocument } from './validate';
export { findComponentReferenceNodeIds, findComponentReferences } from './references';
export {
  collectDesignQualityDiagnostics,
  runDesignQualityChecks,
} from './quality';
export { buildPathIndex, locatePath, suggestFix } from './diagnostics-utils';
