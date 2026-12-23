import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { catchError, firstValueFrom, map, of, shareReplay, Observable } from 'rxjs';
import { API_BASE } from '../../../core/api-base';
import { WorkbenchApi } from '../../../core/workbench.api';

/** A step as GET /api/traces/{correlationId} records it. */
export interface TraceRecord {
  readonly kind: 'capability' | 'model' | 'retrieval';
  readonly name: string;
  readonly status: string;
  readonly reasonCode: string | null;
  readonly durationMs: number;
  readonly input: string | null;
  readonly output: string | null;
}

export interface TraceReading {
  readonly steps: readonly TraceRecord[];
  /** Why there is nothing to show, when there is nothing. */
  readonly unavailable: string | null;
}

export interface Field {
  readonly key: string;
  readonly value: string;
}

/** Reads, on demand, what is needed to explain an answer. */
@Injectable({ providedIn: 'root' })
export class AnswerDetails {
  private readonly http = inject(HttpClient);
  private readonly api = inject(WorkbenchApi);
  private purposes?: Observable<ReadonlyMap<string, string>>;

  /** Capability name to its registered description. */
  purposeByName(): Promise<ReadonlyMap<string, string>> {
    this.purposes ??= this.api.capabilities().pipe(
      map((list) => new Map(list.map((item) => [item.name, item.description]))),
      catchError(() => {
        this.purposes = undefined;
        return of(new Map<string, string>());
      }),
      shareReplay(1),
    );

    return firstValueFrom(this.purposes);
  }

  async trace(correlationId: string): Promise<TraceReading> {
    try {
      const response = await firstValueFrom(
        this.http.get<{ tracingEnabled: boolean; steps: TraceRecord[] }>(
          `${API_BASE}/api/traces/${encodeURIComponent(correlationId)}`,
        ),
      );
      const steps = response.steps.filter((step) => step.kind !== 'model');

      return {
        steps,
        unavailable:
          steps.length > 0
            ? null
            : response.tracingEnabled
              ? 'No input or output was recorded for this answer.'
              : 'Input and output are not recorded: tracing is turned off on the server.',
      };
    } catch (error: unknown) {
      const status = (error as { status?: number }).status;

      return {
        steps: [],
        unavailable:
          status === 403
            ? 'Only an administrator can see tool input and output.'
            : 'Input and output could not be loaded.',
      };
    }
  }
}

const MAX_FIELDS = 6;
const MAX_VALUE = 140;

/** A recorded JSON payload as a few readable key and value pairs. */
export function fieldsOf(payload: string | null): Field[] {
  if (!payload) {
    return [];
  }

  let value: unknown = payload;

  try {
    value = JSON.parse(payload);
  } catch {
    // Plain text, or JSON cut at the server's size cap.
  }

  if (value === null || typeof value !== 'object') {
    return [{ key: '', value: clip(String(value), MAX_VALUE * 3) }];
  }

  const entries = Array.isArray(value)
    ? value.map((item, index) => [`#${index + 1}`, item] as const)
    : Object.entries(value);
  const fields = entries.slice(0, MAX_FIELDS).map(([key, item]) => ({
    key,
    value: clip(typeof item === 'object' ? JSON.stringify(item) : String(item), MAX_VALUE),
  }));

  if (entries.length > MAX_FIELDS) {
    fields.push({ key: '', value: `and ${entries.length - MAX_FIELDS} more` });
  }

  return fields;
}

function clip(text: string, length: number): string {
  return text.length > length ? `${text.slice(0, length)}…` : text;
}
