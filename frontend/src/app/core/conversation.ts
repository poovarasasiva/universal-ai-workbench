import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from './workbench.api';
import { AuditEntry, ChatResult, ChatTurn, ProblemDetails } from './api.types';

/** A message in the thread, plus what the platform recorded about producing it. */
export interface Message {
  readonly id: number;
  readonly role: 'user' | 'assistant';
  text: string;
  /** Present on assistant messages once the answer arrives. */
  result?: ChatResult;
  /** Capability calls behind this answer, read from the audit trail. */
  activity?: AuditEntry[];
  /** Set instead of text when the turn failed. */
  problem?: ProblemDetails;
  readonly at: Date;
}

/**
 * The conversation.
 *
 * Held in a service rather than the page component so the thread survives navigating to
 * Knowledge and back. Losing a conversation because someone checked a document is the kind of
 * small betrayal that makes a tool feel unfinished.
 *
 * Deliberately in memory only. Persisting it would mean deciding where - the browser, where it
 * outlives the session and the tenant switch, or the server, which is a feature with its own
 * retention and isolation questions. Neither is free, and neither was asked for.
 */
@Injectable({ providedIn: 'root' })
export class Conversation {
  private readonly api = inject(WorkbenchApi);
  private nextId = 1;

  readonly messages = signal<Message[]>([]);
  readonly busy = signal(false);

  /** Seconds since the request started, so a slow local model shows progress rather than nothing. */
  readonly elapsed = signal(0);
  private timer?: ReturnType<typeof setInterval>;

  readonly isEmpty = computed(() => this.messages().length === 0);

  /**
   * The turns sent back with the next message.
   *
   * Bounded to the last few exchanges. An unbounded history grows every prompt until it is
   * refused for length or costs more than the question is worth, and the turns that matter for
   * follow-up questions are the recent ones. Failed turns are excluded: a message that errored
   * has no answer, and sending the question again without one invites the model to answer it
   * twice.
   */
  history(): ChatTurn[] {
    const MAX_TURNS = 12;

    return this.messages()
      .filter((message) => !message.problem && message.text.trim().length > 0)
      .slice(-MAX_TURNS)
      .map((message) => ({ role: message.role, text: message.text }));
  }

  reset(): void {
    this.messages.set([]);
  }

  async send(text: string): Promise<void> {
    const trimmed = text.trim();

    if (!trimmed || this.busy()) {
      return;
    }

    // Captured before the user's turn is appended, so the model is not sent the question twice.
    const history = this.history();

    const user: Message = { id: this.nextId++, role: 'user', text: trimmed, at: new Date() };
    const assistant: Message = { id: this.nextId++, role: 'assistant', text: '', at: new Date() };

    this.messages.update((messages) => [...messages, user, assistant]);
    this.startTimer();

    try {
      const answer = await firstValueFrom(this.api.chat(trimmed, history));

      this.patch(assistant.id, (message) => {
        message.text = answer.answer;
        message.result = answer;
      });

      // Asked after the answer and scoped to its correlation id, so what is shown is the
      // system's own record of what executed rather than anything inferred from the prose.
      try {
        const audit = await firstValueFrom(this.api.audit(answer.correlationId));
        const tools = audit.entries.filter((entry) => entry.tool);
        this.patch(assistant.id, (message) => (message.activity = tools));
      } catch {
        // Reading the audit trail needs admin.manage. A caller without it still gets the answer;
        // they simply do not get the activity panel.
        this.patch(assistant.id, (message) => (message.activity = []));
      }
    } catch (error: unknown) {
      this.patch(assistant.id, (message) => (message.problem = toProblem(error)));
    } finally {
      this.stopTimer();
    }
  }

  /** Replaces one message immutably, so the signal actually notifies. */
  private patch(id: number, change: (message: Message) => void): void {
    this.messages.update((messages) =>
      messages.map((message) => {
        if (message.id !== id) {
          return message;
        }

        const copy = { ...message };
        change(copy);
        return copy;
      }),
    );
  }

  private startTimer(): void {
    this.busy.set(true);
    this.elapsed.set(0);
    this.timer = setInterval(() => this.elapsed.update((value) => value + 1), 1000);
  }

  private stopTimer(): void {
    this.busy.set(false);

    if (this.timer) {
      clearInterval(this.timer);
      this.timer = undefined;
    }
  }
}

/** Unwraps an HttpErrorResponse into the ProblemDetails the API actually returned. */
export function toProblem(error: unknown): ProblemDetails {
  const response = error as { error?: ProblemDetails; status?: number; message?: string };

  if (response?.error && typeof response.error === 'object') {
    return response.error;
  }

  return {
    title: 'Request failed',
    status: response?.status,
    detail: response?.message ?? 'The request could not be completed.',
  };
}
