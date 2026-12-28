import { inject } from 'vue';
import type { InjectionKey } from 'vue';
import type { Diagnostic, DiagnosticSeverity } from '../../shared/contracts';

export interface RendererDiagnosticsReporter {
  report(diagnostic: Diagnostic): void;
}

export const RENDERER_DIAGNOSTICS_KEY: InjectionKey<RendererDiagnosticsReporter> = Symbol(
  'form9.renderer-diagnostics',
);

export function injectDiagnosticsReporter(): RendererDiagnosticsReporter | undefined {
  return inject(RENDERER_DIAGNOSTICS_KEY, undefined);
}

export function createRuntimeDiagnostic(
  code: string,
  message: string,
  path?: string,
  options: { severity?: DiagnosticSeverity; relatedRef?: string; source?: string } = {},
): Diagnostic {
  return {
    severity: options.severity ?? 'error',
    code,
    message,
    ...(path ? { path } : {}),
    source: options.source ?? 'ui-runtime',
    ...(options.relatedRef ? { related_ref: options.relatedRef } : {}),
  };
}
