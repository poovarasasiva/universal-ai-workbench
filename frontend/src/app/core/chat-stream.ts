import { Injectable, inject } from '@angular/core';
import { API_BASE } from './api-base';
import { Session } from './session';

/** One thing the platform did, as it happens. Mirrors ActivityEvent on the server. */
export interface ActivityItem {
  id: string;
  kind: 'model' | 'capability' | 'retrieval' | 'guardrail' | 'workflow';
  status: 'started' | 'succeeded' | 'failed' | 'denied' | 'skipped';
  label: string;
  detail: string | null;
  durationMs: number | null;
  at: string;
}

export interface StreamHandlers {
  onToken(text: string): void;
  onActivity(item: ActivityItem): void;
  onError(code: string, message: string): void;
  onDone(correlationId: string, conversationId: string | null): void;
}

/**
 * Reads the assistant's server-sent event stream.
 *
 * Written against fetch rather than EventSource, for one reason that settles it: EventSource
 * cannot send an Authorization header or a request body. It only issues a plain GET, which would
 * mean either putting a bearer token in a query string - where it lands in every access log and
 * browser history - or opening the endpoint without authentication. Neither is acceptable for a
 * surface that can call capabilities.
 *
 * So the parsing is done here. It is about forty lines, and it buys a normal POST with a normal
 * header through the same authentication and rate limiting as every other call.
 */
@Injectable({ providedIn: 'root' })
export class ChatStream {
  private readonly session = inject(Session);

  async send(
    message: string,
    history: { role: string; text: string }[],
    conversationId: string | null,
    handlers: StreamHandlers,
    signal?: AbortSignal,
  ): Promise<void> {
    const response = await fetch(`${API_BASE}/api/chat/stream`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${this.session.bearer() ?? ''}`,
      },
      // When a conversation id is supplied the server owns the history and ignores ours. The
      // local turns are still sent so a client that has not adopted threads keeps working.
      body: JSON.stringify({ message, history, conversationId }),
      signal,
    });

    if (!response.ok || !response.body) {
      // A failure before the stream opens is an ordinary HTTP problem - a 401, a 429, a quota -
      // and arrives as ProblemDetails rather than as an event.
      const problem = await response.json().catch(() => null);

      handlers.onError(
        problem?.code ?? `http.${response.status}`,
        problem?.detail ?? problem?.title ?? 'The request failed.',
      );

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

        // Events are separated by a blank line. A chunk can end mid-event, so anything after the
        // last separator stays in the buffer for the next read rather than being parsed early.
        const events = buffer.split('\n\n');
        buffer = events.pop() ?? '';

        for (const raw of events) {
          this.dispatch(raw, handlers);
        }
      }
    } finally {
      reader.releaseLock();
    }
  }

  private dispatch(raw: string, handlers: StreamHandlers): void {
    let name = 'message';
    let data = '';

    for (const line of raw.split('\n')) {
      if (line.startsWith('event:')) {
        name = line.slice(6).trim();
      } else if (line.startsWith('data:')) {
        data += line.slice(5).trim();
      }
    }

    if (!data) {
      return;
    }

    let payload: Record<string, unknown>;

    try {
      payload = JSON.parse(data);
    } catch {
      // A malformed frame is dropped rather than killing the stream. The answer in progress is
      // worth more than strictness about one event.
      return;
    }

    switch (name) {
      case 'token':
        handlers.onToken(String(payload['text'] ?? ''));
        break;
      case 'activity':
        handlers.onActivity(payload as unknown as ActivityItem);
        break;
      case 'error':
        handlers.onError(String(payload['code'] ?? 'error'), String(payload['message'] ?? ''));
        break;
      case 'done':
        handlers.onDone(
          String(payload['correlationId'] ?? ''),
          // The server tells us which thread this turn joined, including when it created one.
          payload['conversationId'] ? String(payload['conversationId']) : null,
        );
        break;
    }
  }
}
