import { HttpClient } from '@angular/common/http';
import { Injectable, Injector, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../../core/api-base';
import { AuditEntry, Capability } from '../../../core/api.types';
import { WorkflowCatalog } from './workflow-catalog';

interface TraceStep {
  readonly kind: string;
  readonly name: string;
  readonly input: unknown;
  readonly output: unknown;
  readonly durationMs: number | null;
}

/** One capability call, with what it is for and, when tracing is on, what went in and out. */
export interface CapabilityCall {
  readonly tool: string;
  readonly risk: string;
  readonly result: string;
  readonly purpose: string | null;
  readonly input: string | null;
  readonly output: string | null;
}

export type TraceState = 'ok' | 'off' | 'unavailable';

@Injectable({ providedIn: 'root' })
export class RunTrace {
  private readonly injector = inject(Injector);

  async describe(
    correlationId: string,
    entries: readonly AuditEntry[],
  ): Promise<{ calls: CapabilityCall[]; trace: TraceState }> {
    let capabilities: readonly Capability[] = [];
    let steps: TraceStep[] = [];
    let trace: TraceState = 'unavailable';

    try {
      capabilities = await this.injector.get(WorkflowCatalog).capabilities();
    } catch {
      // The calls still list; they just carry no description.
    }

    try {
      const response = await firstValueFrom(
        this.injector
          .get(HttpClient)
          .get<{ tracingEnabled: boolean; steps: TraceStep[] }>(
            `${API_BASE}/api/traces/${encodeURIComponent(correlationId)}`,
          ),
      );

      steps = response.steps.filter((step) => step.kind === 'capability');
      trace = response.tracingEnabled ? 'ok' : 'off';
    } catch {
      // Needs admin.manage.
    }

    const calls = entries.map((entry) => {
      const found = steps.findIndex((step) => step.name === entry.tool);
      const step = found >= 0 ? steps.splice(found, 1)[0] : undefined;
      const description = capabilities.find((item) => item.name === entry.tool)?.description;

      return {
        tool: entry.tool ?? '',
        risk: entry.risk,
        result: entry.result,
        purpose: description ? (description.match(/^.*?[.!?](\s|$)/)?.[0] ?? description).trim() : null,
        input: short(step?.input),
        output: short(step?.output),
      };
    });

    return { calls, trace };
  }
}

function short(value: unknown): string | null {
  if (value === null || value === undefined || value === '') {
    return null;
  }

  const text = typeof value === 'string' ? value : JSON.stringify(value);

  return text.length > 220 ? `${text.slice(0, 220)}…` : text;
}
