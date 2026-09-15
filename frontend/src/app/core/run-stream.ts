import { Injectable, inject } from '@angular/core';
import { API_BASE } from './api-base';
import { Session } from './session';

/** One journal event, as the server sends it. */
export interface RunEvent {
  readonly sequence: number;
  readonly type: string;
  readonly name: string | null;
  readonly metadata: Record<string, unknown> | null;
  readonly traceCorrelationId: string | null;
  readonly at: string;
}

/**
 * Reads a run's journal as it happens.
 *
 * Written against fetch rather than EventSource for the same reason the chat stream is: EventSource
 * issues a plain GET and cannot send an Authorization header, which would mean putting a bearer
 * token in a query string - where it lands in every access log and browser history - or opening the
 * endpoint without authentication.
 *
 * It also means `Last-Event-ID` is sent explicitly rather than by the browser. That is a small loss
 * of convenience and no loss of behaviour: the caller keeps the last sequence it saw and passes it
 * on reconnect, which is what the browser would have done.
 */
@Injectable({ providedIn: 'root' })
export class RunStream {
  private readonly session = inject(Session);

  /**
   * Opens the stream and calls back for each event until the run ends or the signal aborts.
   *
   * Resolves when the server closes the stream, which it does on a terminal event. A failure to
   * open is reported by resolving too, not by throwing: the caller's fallback is to keep polling,
   * and a stream that cannot be opened is a reason to poll rather than an error to show a user.
   */
  async watch(
    runId: string,
    afterSequence: number,
    onEvent: (event: RunEvent) => void,
    signal: AbortSignal,
  ): Promise<void> {
    const headers: Record<string, string> = {
      Authorization: `Bearer ${this.session.bearer() ?? ''}`,
    };

    if (afterSequence > 0) {
      headers['Last-Event-ID'] = String(afterSequence);
    }

    let response: Response;

    try {
      response = await fetch(`${API_BASE}/api/workflows/${runId}/stream`, { headers, signal });
    } catch {
      // Aborted, offline, or refused. The caller falls back to polling.
      return;
    }

    if (!response.ok || !response.body) {
      return;
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = '';

    try {
      for (;;) {
        const { done, value } = await reader.read();

        if (done) {
          break;
        }

        buffer += decoder.decode(value, { stream: true });

        // Events are separated by a blank line. A chunk can end mid-event, so whatever follows the
        // last separator stays buffered rather than being parsed as a whole event too early.
        const chunks = buffer.split('\n\n');
        buffer = chunks.pop() ?? '';

        for (const chunk of chunks) {
          const event = parse(chunk);

          if (event) {
            onEvent(event);
          }
        }
      }
    } catch {
      // A dropped connection mid-stream. Returning hands control back to the caller, which
      // reconnects from the last sequence it saw.
    } finally {
      reader.releaseLock();
    }
  }
}

function parse(chunk: string): RunEvent | null {
  const data = chunk
    .split('\n')
    .filter((line) => line.startsWith('data:'))
    .map((line) => line.slice(5).trim())
    .join('\n');

  if (!data) {
    return null;
  }

  try {
    return JSON.parse(data) as RunEvent;
  } catch {
    // A malformed event is dropped rather than allowed to end the stream. The run is still
    // running, and the next event - or the polling fallback - will catch the page up.
    return null;
  }
}
