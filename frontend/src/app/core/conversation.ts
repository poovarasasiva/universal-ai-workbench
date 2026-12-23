import { Injectable, computed, effect, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from './workbench.api';
import { ActivityItem, ChatStream } from './chat-stream';
import { Session } from './session';
import { toProblem } from './problem';
import { trimRepetition } from './repetition';
import { AuditEntry, ChatResult, ChatTurn, ProblemDetails } from './api.types';

/** A message in the thread, plus what the platform recorded about producing it. */
export interface Message {
  readonly id: number;
  readonly role: 'user' | 'assistant';
  text: string;
  /** Present on assistant messages once the answer arrives. */
  result?: ChatResult;
  /** Capability calls behind this answer, read from the audit trail once it finishes. */
  activity?: AuditEntry[];
  /** What the platform did, as it happened. Streamed, so it fills in while the answer forms. */
  live: ActivityItem[];
  /** Set once the stream reports the answer complete. */
  correlationId?: string;
  /** Set instead of text when the turn failed. */
  problem?: ProblemDetails;
  /** Why the answer was cut short, when the app stopped it. */
  notice?: string;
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
  private readonly stream = inject(ChatStream);
  private readonly session = inject(Session);
  private nextId = 1;
  private abort?: AbortController;

  readonly messages = signal<Message[]>([]);
  readonly busy = signal(false);

  /**
   * The answer currently being streamed, kept out of the thread so that appending a token does
   * not rewrite the conversation. `streaming` is the id of the message it belongs to.
   */
  readonly streaming = signal<number | null>(null);
  readonly streamingText = signal('');

  private buffer = '';
  private frame?: number;

  /** Whose conversation this is, as tenant/user. Null when nobody is signed in. */
  private owner: string | null = null;

  /**
   * The server-side thread this conversation belongs to, once one exists.
   *
   * Null means the server has not told us yet - either this is the first turn, or conversations
   * are switched off in the deployment. Either way the local turns are still sent, so the chat
   * works exactly as it did before threads existed.
   */
  readonly conversationId = signal<string | null>(null);

  constructor() {
    // Adopt whoever is signed in right now, so the effect's first run is a no-op.
    //
    // Without this the first run always sees owner=null against a real identity and discards -
    // harmless at application start, where the thread is empty, but only by luck. Reading the
    // identity here makes "the thread belongs to this user" true from construction rather than
    // from whenever change detection first happens to run.
    this.owner = identityOf(this.session.current());

    // The thread belongs to whoever was signed in, and this service is root-provided so it
    // outlives every page. Without this, signing out and back in as a different tenant showed the
    // previous tenant's questions and answers still in the transcript - a leak in the interface,
    // even though the server never sent a byte of it to the new session.
    //
    // Keyed on identity rather than on isSignedIn, so switching user or tenant clears it too.
    effect(() => {
      const key = identityOf(this.session.current());

      if (key !== this.owner) {
        this.owner = key;
        this.discard();
      }
    });
  }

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

    // A new chat is a new thread. Keeping the id would append the next question to the thread the
    // user just asked to leave.
    this.conversationId.set(null);
  }

  /**
   * Throws the conversation away, including anything in flight.
   *
   * Distinct from reset(), which is the user asking for a new chat. This is the thread ceasing to
   * belong to anyone - so the request in progress is aborted rather than left streaming a previous
   * user's answer into a cleared screen.
   */
  private discard(): void {
    this.abort?.abort();
    this.abort = undefined;

    this.buffer = '';
    this.streaming.set(null);
    this.streamingText.set('');
    this.messages.set([]);
    this.conversationId.set(null);
    this.stopTimer();
  }

  async send(text: string): Promise<void> {
    const trimmed = text.trim();

    if (!trimmed || this.busy()) {
      return;
    }

    // Captured before the user's turn is appended, so the model is not sent the question twice.
    const history = this.history();

    const user: Message = {
      id: this.nextId++,
      role: 'user',
      text: trimmed,
      at: new Date(),
      live: [],
    };
    const assistant: Message = {
      id: this.nextId++,
      role: 'assistant',
      text: '',
      at: new Date(),
      live: [],
    };

    this.messages.update((messages) => [...messages, user, assistant]);

    // The in-flight answer renders from its own small signal rather than from the thread. See
    // appendToken.
    this.streaming.set(assistant.id);
    this.streamingText.set('');
    this.buffer = '';

    this.startTimer();

    this.abort = new AbortController();
    let correlationId = '';
    let failed = false;
    const started = performance.now();

    try {
      await this.stream.send(
        trimmed,
        history,
        this.conversationId(),
        {
          onToken: (token) => this.appendToken(token),

          onActivity: (item) =>
            this.patch(assistant.id, (message) => {
              // A finishing event replaces the opening one with the same id, so a row becomes its
              // own result rather than the panel filling with pairs.
              const existing = message.live.findIndex((entry) => entry.id === item.id);

              message.live =
                existing >= 0
                  ? message.live.map((entry, index) => (index === existing ? item : entry))
                  : [...message.live, item];
            }),

          onError: (code, detail) => {
            failed = true;
            this.patch(assistant.id, (message) => {
              message.problem = { title: 'The assistant could not answer', detail, code };
            });
          },

          onDone: (id, thread) => {
            correlationId = id;

            // Adopted on the first turn, so every turn after it continues the same thread. The
            // server is the one that knows: it created the thread, and it decides whether threads
            // are on at all.
            if (thread) {
              this.conversationId.set(thread);
            }
          },
        },
        this.abort.signal,
      );

      // Before the result is assembled below, which reads message.text. The finally block calls
      // this too and it is idempotent - that call is the safety net for the cancelled and failed
      // paths, which never reach here.
      this.commitStreamedText(assistant.id);

      if (!failed) {
        const durationMs = Math.round(performance.now() - started);

        this.patch(assistant.id, (message) => {
          message.correlationId = correlationId;
          message.result = {
            answer: message.text,
            correlationId,
            // The stream does not carry these; the activity panel reports the model and the
            // token counts instead, from the events themselves.
            modelId: modelFrom(message.live),
            warnings: [],
            inputTokens: null,
            outputTokens: null,
            durationMs,
          };
        });

        await this.loadAudit(assistant.id, correlationId);
      }
    } catch (error: unknown) {
      // An abort is the user's own doing and is not a failure to report.
      if (!(error instanceof DOMException && error.name === 'AbortError')) {
        this.patch(assistant.id, (message) => (message.problem = toProblem(error)));
      }
    } finally {
      // In finally, not on the success path: a cancelled answer keeps what had already streamed,
      // and an answer that failed halfway keeps the part that arrived before it did. Committing
      // only on success would silently discard both.
      this.commitStreamedText(assistant.id);

      this.abort = undefined;
      this.stopTimer();
    }
  }

  /** Stops the answer in progress. What has already streamed is kept. */
  cancel(): void {
    this.abort?.abort();
  }

  /**
   * Reads the audit trail for this turn once it is finished.
   *
   * The live panel shows what the platform reported while working; this is the system's own
   * durable record of the same thing. They agree, and the second one is the one that survives a
   * refresh - so the panel keeps showing something after the stream is long gone.
   */
  private async loadAudit(messageId: number, correlationId: string): Promise<void> {
    if (!correlationId) {
      return;
    }

    try {
      const audit = await firstValueFrom(this.api.audit(correlationId));
      const tools = audit.entries.filter((entry) => entry.tool);
      this.patch(messageId, (message) => (message.activity = tools));
    } catch {
      // Reading the audit trail needs admin.manage. A caller without it still gets the answer and
      // the live panel; they simply do not get the durable record.
      this.patch(messageId, (message) => (message.activity = []));
    }
  }

  /**
   * Appends one streamed token.
   *
   * This is the hot path of the whole application, and it used to rewrite the conversation on
   * every token: patch() maps the entire message array and allocates a fresh object for the
   * message being edited, then notifies. At a few hundred tokens per answer that is a few hundred
   * full re-renders of the thread, each one proportional to how long the conversation already is
   * - so the chat got measurably slower the more you used it, which is exactly the complaint.
   *
   * Two changes fix it. The in-flight text lives in its own signal, so appending touches one
   * string instead of the thread. And updates are coalesced to one per animation frame: the model
   * emits tokens faster than the screen can show them, so rendering each one individually is work
   * nobody can see. Everything still arrives - the buffer is only ever delayed by a frame.
   */
  private appendToken(token: string): void {
    // Events already read from the same network chunk still arrive after a stop.
    if (this.abort?.signal.aborted) {
      return;
    }

    this.buffer += token;

    if (this.frame !== undefined) {
      return;
    }

    this.frame = requestAnimationFrame(() => {
      this.frame = undefined;
      this.flushTokens();
    });
  }

  /** Moves the streamed text into the thread, where it becomes part of the conversation. */
  private commitStreamedText(messageId: number): void {
    this.flushTokens();

    const streamed = this.streamingText();

    if (streamed.length > 0) {
      this.patch(messageId, (message) => (message.text = streamed));
    }

    this.streaming.set(null);
    this.streamingText.set('');
  }

  private flushTokens(): void {
    if (this.frame !== undefined) {
      cancelAnimationFrame(this.frame);
      this.frame = undefined;
    }

    if (this.buffer.length === 0) {
      return;
    }

    const pending = this.buffer;
    this.buffer = '';
    this.streamingText.update((text) => text + pending);
    this.stopIfRepeating();
  }

  private stopIfRepeating(): void {
    const id = this.streaming();
    const trimmed = trimRepetition(this.streamingText());

    if (id === null || trimmed === null) {
      return;
    }

    this.streamingText.set(trimmed);
    this.patch(id, (message) => {
      message.notice = 'Stopped here: the model started repeating itself. Try asking again.';
    });
    this.abort?.abort();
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

/** Picks the model name out of the streamed events, since the stream carries no summary. */
function modelFrom(items: ActivityItem[]): string {
  return items.find((item) => item.kind === 'model')?.label ?? 'unknown';
}

/** Identity as a comparable key. Null when signed out. */
function identityOf(current: { tenantId: string; userId: string } | null): string | null {
  return current ? `${current.tenantId}/${current.userId}` : null;
}
