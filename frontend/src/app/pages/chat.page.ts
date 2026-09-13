import { Component, ElementRef, ViewChild, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Conversation, Message } from '../core/conversation';
import { IconComponent } from '../core/icons';
import { Session } from '../core/session';

/**
 * The assistant surface.
 *
 * Two things are kept apart here, and keeping them apart is the whole design.
 *
 * The **conversation** is what a person reads: their questions and the answers. Nothing else
 * belongs in it. A line like "thinking, a local model on CPU takes a few seconds" used to appear
 * as though the assistant had said it, which is both untrue and unreadable - the assistant said
 * no such thing, the interface did.
 *
 * The **execution** is what the platform did: which capabilities ran, whether they succeeded, and
 * what it cost. That is genuinely useful - an answer about business data with no tool call behind
 * it was produced by the model rather than from your data, and the two read identically as prose.
 * So it is shown, but folded away beneath each answer rather than mixed into the thread.
 */
@Component({
  selector: 'app-chat',
  imports: [FormsModule, IconComponent],
  template: `
    <div class="chat">
      <header class="chat-head">
        <div>
          <h1>Chat</h1>
          <p class="dim" style="margin:0;font-size:13px">
            Answers come from capabilities the assistant is permitted to call.
          </p>
        </div>

        @if (!conversation.isEmpty()) {
          <button class="secondary small" (click)="conversation.reset()" [disabled]="conversation.busy()">
            <app-icon name="plus" [size]="13" />
            New chat
          </button>
        }
      </header>

      <div class="thread" #thread>
        @if (conversation.isEmpty()) {
          <div class="welcome">
            <div class="welcome-mark"><app-icon name="sparkle" [size]="26" /></div>
            <h2>How can I help?</h2>
            <p class="dim">
              Ask about an order, a customer or an incident. The assistant looks the answer up
              rather than recalling it.
            </p>

            <div class="suggestions">
              @for (example of examples; track example) {
                <button class="suggestion" (click)="sendExample(example)">
                  <app-icon name="search" [size]="14" />
                  {{ example }}
                </button>
              }
            </div>
          </div>
        }

        @for (message of conversation.messages(); track message.id) {
          @if (message.role === 'user') {
            <div class="turn user">
              <div class="bubble">{{ message.text }}</div>
            </div>
          } @else {
            <div class="turn assistant">
              <div class="avatar"><app-icon name="sparkle" [size]="15" /></div>

              <div class="body">
                @if (message.problem; as failure) {
                  <div class="notice error" style="margin-top:0">
                    <strong>{{ failure.title }}</strong>
                    <div>{{ failure.detail }}</div>
                    @if (failure.code) {
                      <div class="mono" style="margin-top:4px;opacity:0.8">{{ failure.code }}</div>
                    }
                  </div>
                } @else if (message.text) {
                  <div class="answer">{{ message.text }}</div>

                  @for (warning of message.result?.warnings ?? []; track warning) {
                    <div class="notice warn">{{ warning }}</div>
                  }

                  <div class="tools">
                    @if (message.result; as answer) {
                      <span class="tool-chip">
                        <app-icon name="clock" [size]="12" />
                        {{ (answer.durationMs / 1000).toFixed(1) }}s
                      </span>
                      <span class="tool-chip">
                        <app-icon name="sparkle" [size]="12" />
                        {{ answer.modelId }}
                      </span>
                      @if (answer.inputTokens !== null) {
                        <span class="tool-chip">
                          {{ answer.inputTokens }} in / {{ answer.outputTokens }} out
                        </span>
                      }
                    }

                    @if (message.activity !== undefined) {
                      <button class="tool-chip toggle" (click)="toggle(message.id)">
                        <app-icon [name]="isOpen(message.id) ? 'chevronDown' : 'chevron'" [size]="12" />
                        @if (message.activity.length === 0) {
                          No capability called
                        } @else {
                          {{ message.activity.length }}
                          {{ message.activity.length === 1 ? 'capability' : 'capabilities' }}
                        }
                      </button>
                    }
                  </div>

                  @if (isOpen(message.id)) {
                    <div class="activity">
                      @if ((message.activity ?? []).length === 0) {
                        <div class="notice warn" style="margin:0">
                          Nothing was looked up. This answer came from the model itself rather than
                          from your data &mdash; treat any specific fact in it as unverified.
                        </div>
                      } @else {
                        @for (entry of message.activity ?? []; track entry.timestampUtc) {
                          <div class="activity-row">
                            <app-icon name="tool" [size]="13" />
                            <span class="mono name">{{ entry.tool }}</span>
                            <span class="badge"
                                  [class.ok]="entry.result === 'succeeded'"
                                  [class.danger]="entry.result === 'denied'"
                                  [class.warn]="entry.result === 'failed'">
                              {{ entry.result }}
                            </span>
                            @if (entry.reasonCode) {
                              <span class="mono dim">{{ entry.reasonCode }}</span>
                            }
                          </div>
                        }
                      }
                    </div>
                  }
                } @else {
                  <!-- The status indicator. Not a chat message: it is the interface reporting on
                       itself, and it is replaced by the answer rather than sitting above it. -->
                  <div class="working">
                    <span class="dots"><i></i><i></i><i></i></span>
                    <span>Working</span>
                    @if (conversation.elapsed() > 0) {
                      <span class="dim">{{ conversation.elapsed() }}s</span>
                    }
                    @if (conversation.elapsed() >= 8) {
                      <span class="dim hint">
                        &middot; a local model on CPU takes a few seconds; the first call after a
                        restart also loads it
                      </span>
                    }
                    <button class="tool-chip" (click)="conversation.cancel()">Stop</button>
                  </div>
                }

                <!-- Live execution. Shown open while the turn is running, because that is when
                     it answers "is anything happening?", and collapsed to a summary afterwards. -->
                @if (message.live.length > 0) {
                  <div class="live" [class.running]="!message.result && !message.problem">
                    @for (item of message.live; track item.id) {
                      <div class="live-row" [class.pending]="item.status === 'started'">
                        <span class="live-icon" [class]="'k-' + item.kind">
                          <app-icon [name]="iconFor(item.kind)" [size]="12" />
                        </span>

                        <span class="live-label">{{ item.label }}</span>

                        @if (item.detail) {
                          <span class="live-detail dim">{{ item.detail }}</span>
                        }

                        <span class="live-end">
                          @if (item.durationMs !== null) {
                            <span class="dim">{{ item.durationMs }}ms</span>
                          }
                          @switch (item.status) {
                            @case ('started') { <span class="spinner"></span> }
                            @case ('succeeded') { <app-icon name="check" [size]="12" /> }
                            @case ('denied') { <span class="badge danger">denied</span> }
                            @case ('skipped') { <span class="badge warn">waiting</span> }
                            @default { <span class="badge danger">failed</span> }
                          }
                        </span>
                      </div>
                    }
                  </div>
                }
              </div>
            </div>
          }
        }
      </div>

      <div class="composer">
        <div class="composer-box">
          <textarea
            #input
            rows="1"
            [(ngModel)]="draft"
            (input)="autoGrow()"
            (keydown.enter)="onEnter($event)"
            [placeholder]="conversation.busy() ? 'Waiting for a reply...' : 'Ask anything about your data'"
            [disabled]="conversation.busy()"
          ></textarea>

          <button
            class="send"
            (click)="send()"
            [disabled]="conversation.busy() || !draft.trim()"
            [attr.aria-label]="'Send message'"
          >
            <app-icon name="send" [size]="15" />
          </button>
        </div>

        <div class="composer-hint dim">
          <span><strong>Enter</strong> to send &middot; <strong>Shift + Enter</strong> for a new line</span>
          <span>{{ session.current()?.tenantId }} &middot; {{ session.current()?.roles?.join(', ') }}</span>
        </div>
      </div>
    </div>
  `,
  styles: [
    `
      /* A column that fills the viewport: the thread scrolls, the composer does not. Anchoring
         the composer is what makes this feel like a conversation rather than a form. */
      .chat {
        display: flex;
        flex-direction: column;
        height: calc(100vh - var(--topbar-height) - 56px);
        max-width: 860px;
        margin: 0 auto;
      }

      .chat-head {
        display: flex;
        align-items: flex-start;
        justify-content: space-between;
        gap: 16px;
        padding-bottom: 16px;
        border-bottom: 1px solid var(--border-subtle);
      }

      .chat-head h1 {
        margin: 0 0 2px;
        font-size: 20px;
      }

      .thread {
        flex: 1;
        overflow-y: auto;
        padding: 24px 4px 8px;
        scroll-behavior: smooth;
      }

      /* Centres the empty state in the available space rather than stacking it at the top. */
      .thread:has(.welcome) {
        display: grid;
        place-content: center;
      }

      /* ---- Empty state ---- */

      .welcome {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: 8px;
        padding: 48px 16px;
        text-align: center;
      }

      .welcome-mark {
        display: grid;
        place-items: center;
        width: 52px;
        height: 52px;
        margin-bottom: 8px;
        border-radius: 12px;
        background: var(--b50);
        color: var(--b400);
      }

      .welcome h2 {
        margin: 0;
        font-size: 20px;
      }

      .welcome p {
        max-width: 44ch;
      }

      .suggestions {
        display: flex;
        flex-direction: column;
        gap: 8px;
        width: 100%;
        max-width: 460px;
        margin-top: 16px;
      }

      .suggestion {
        justify-content: flex-start;
        height: auto;
        padding: 12px 14px;
        background: var(--surface);
        border: 1px solid var(--border);
        color: var(--text);
        font-weight: 400;
        text-align: left;
      }

      .suggestion:hover:not(:disabled) {
        background: var(--n10);
        border-color: var(--b100);
      }

      /* ---- Turns ---- */

      .turn {
        margin-bottom: 20px;
      }

      .turn.user {
        display: flex;
        justify-content: flex-end;
      }

      .turn.user .bubble {
        max-width: 78%;
        padding: 10px 14px;
        background: var(--b400);
        border-radius: 12px 12px 3px 12px;
        color: #fff;
        white-space: pre-wrap;
        line-height: 1.5;
      }

      .turn.assistant {
        display: grid;
        grid-template-columns: 28px 1fr;
        gap: 12px;
      }

      .turn.assistant .avatar {
        display: grid;
        place-items: center;
        width: 28px;
        height: 28px;
        border-radius: 6px;
        background: var(--b50);
        color: var(--b400);
      }

      .turn.assistant .body {
        min-width: 0;
        padding-top: 3px;
      }

      .answer {
        white-space: pre-wrap;
        line-height: 1.6;
      }

      /* ---- Status indicator ---- */

      .working {
        display: flex;
        align-items: center;
        gap: 8px;
        color: var(--text-subtle);
        font-size: 13px;
      }

      .working .hint {
        font-size: 12px;
      }

      .dots {
        display: inline-flex;
        gap: 3px;
      }

      .dots i {
        width: 5px;
        height: 5px;
        border-radius: 50%;
        background: var(--b100);
        animation: pulse 1.2s ease-in-out infinite;
      }

      .dots i:nth-child(2) {
        animation-delay: 0.15s;
      }

      .dots i:nth-child(3) {
        animation-delay: 0.3s;
      }

      @keyframes pulse {
        0%,
        60%,
        100% {
          opacity: 0.25;
          transform: translateY(0);
        }
        30% {
          opacity: 1;
          transform: translateY(-2px);
        }
      }

      /* Respects a system preference for less motion: the dots hold steady instead. */
      @media (prefers-reduced-motion: reduce) {
        .dots i {
          animation: none;
          opacity: 0.6;
        }
      }

      /* ---- Live execution ---- */

      .live {
        margin-top: 10px;
        border: 1px solid var(--border-subtle);
        border-radius: 6px;
        background: var(--n10);
        overflow: hidden;
      }

      /* A quiet left rule while the turn is running, so the panel reads as active without
         animating anything large enough to be distracting next to streaming text. */
      .live.running {
        border-left: 2px solid var(--b100);
      }

      .live-row {
        display: grid;
        grid-template-columns: 20px auto 1fr auto;
        align-items: center;
        gap: 8px;
        padding: 6px 10px;
        border-bottom: 1px solid var(--border-subtle);
        font-size: 12.5px;
      }

      .live-row:last-child {
        border-bottom: none;
      }

      .live-row.pending {
        background: var(--b50);
      }

      .live-icon {
        display: grid;
        place-items: center;
        width: 20px;
        height: 20px;
        border-radius: 4px;
        color: var(--n500);
        background: var(--n30);
      }

      /* Colour by what kind of work it is, so a glance separates model time from tool calls. */
      .live-icon.k-model {
        background: var(--p50);
        color: var(--p400);
      }

      .live-icon.k-capability {
        background: var(--b50);
        color: var(--b400);
      }

      .live-icon.k-retrieval {
        background: var(--g50);
        color: var(--g400);
      }

      .live-label {
        font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
        font-size: 12px;
        font-weight: 600;
        color: var(--text);
      }

      .live-detail {
        min-width: 0;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }

      .live-end {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        color: var(--g400);
      }

      .spinner {
        width: 11px;
        height: 11px;
        border: 2px solid var(--b75);
        border-top-color: var(--b400);
        border-radius: 50%;
        animation: spin 0.7s linear infinite;
      }

      @keyframes spin {
        to {
          transform: rotate(360deg);
        }
      }

      @media (prefers-reduced-motion: reduce) {
        .spinner {
          animation-duration: 2s;
        }
      }

      /* ---- Execution detail ---- */

      .tools {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 6px;
        margin-top: 10px;
      }

      .tool-chip {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        height: 22px;
        padding: 0 8px;
        border: 1px solid var(--border-subtle);
        border-radius: 11px;
        background: var(--n10);
        color: var(--text-subtlest);
        font-size: 11.5px;
        font-weight: 500;
      }

      button.tool-chip {
        cursor: pointer;
      }

      button.tool-chip:hover {
        background: var(--n30);
        color: var(--n500);
      }

      .activity {
        margin-top: 10px;
        padding: 12px;
        background: var(--n10);
        border: 1px solid var(--border-subtle);
        border-radius: 6px;
      }

      .activity-row {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 5px 0;
        color: var(--text-subtle);
      }

      .activity-row .name {
        font-weight: 600;
        color: var(--text);
      }

      /* ---- Composer ---- */

      .composer {
        padding-top: 12px;
      }

      .composer-box {
        display: flex;
        align-items: flex-end;
        gap: 8px;
        padding: 8px 8px 8px 14px;
        background: var(--surface);
        border: 2px solid var(--border);
        border-radius: 10px;
        transition: border-color 0.1s ease;
      }

      .composer-box:focus-within {
        border-color: var(--b400);
      }

      .composer-box textarea {
        flex: 1;
        min-height: 24px;
        max-height: 180px;
        padding: 4px 0;
        background: transparent;
        border: none;
        resize: none;
        line-height: 1.5;
      }

      .composer-box textarea:hover,
      .composer-box textarea:focus {
        background: transparent;
        outline: none;
      }

      button.send {
        width: 32px;
        height: 32px;
        padding: 0;
        border-radius: 8px;
        flex: none;
      }

      .composer-hint {
        display: flex;
        justify-content: space-between;
        gap: 12px;
        margin-top: 6px;
        font-size: 11.5px;
      }
    `,
  ],
})
export class ChatPage {
  protected readonly conversation = inject(Conversation);
  protected readonly session = inject(Session);

  @ViewChild('thread') private thread?: ElementRef<HTMLDivElement>;
  @ViewChild('input') private input?: ElementRef<HTMLTextAreaElement>;

  protected draft = '';
  private readonly open = signal<Set<number>>(new Set());

  protected readonly examples = [
    'What is the status of order ORD-1001?',
    'Tell me about customer CUST-1001.',
    'Which customers have Logistics in their name?',
  ];

  constructor() {
    // Follows the newest turn as it arrives. Reading messages() is what registers the dependency,
    // so this runs on every change to the thread rather than on a timer.
    effect(() => {
      // Only once there is a thread to follow. Scrolling an empty view pushes the welcome panel
      // off the top, which is how this first behaved.
      if (this.conversation.messages().length === 0) {
        return;
      }

      queueMicrotask(() => this.scrollToBottom());
    });
  }

  /** Maps an activity kind to its glyph. Unknown kinds fall back rather than rendering nothing. */
  protected iconFor(kind: string): string {
    switch (kind) {
      case 'model':
        return 'sparkle';
      case 'capability':
        return 'tool';
      case 'retrieval':
        return 'search';
      case 'guardrail':
        return 'shield';
      default:
        return 'workflows';
    }
  }

  protected isOpen(id: number): boolean {
    return this.open().has(id);
  }

  protected toggle(id: number): void {
    this.open.update((open) => {
      const next = new Set(open);
      next.has(id) ? next.delete(id) : next.add(id);
      return next;
    });
  }

  protected onEnter(event: Event): void {
    const keyboard = event as KeyboardEvent;

    // Shift+Enter writes a newline; Enter alone sends. The other way round is the convention in
    // a form, and the wrong one in a conversation.
    if (keyboard.shiftKey) {
      return;
    }

    keyboard.preventDefault();
    this.send();
  }

  protected sendExample(example: string): void {
    this.draft = example;
    this.send();
  }

  protected async send(): Promise<void> {
    const text = this.draft;

    if (!text.trim() || this.conversation.busy()) {
      return;
    }

    // Cleared immediately, so the box is ready for the next question rather than holding a
    // message that has already been sent.
    this.draft = '';
    this.resetHeight();

    await this.conversation.send(text);

    this.input?.nativeElement.focus();
  }

  /** Grows the box with the text, to a ceiling, after which it scrolls. */
  protected autoGrow(): void {
    const element = this.input?.nativeElement;

    if (!element) {
      return;
    }

    element.style.height = 'auto';
    element.style.height = `${Math.min(element.scrollHeight, 180)}px`;
  }

  private resetHeight(): void {
    const element = this.input?.nativeElement;

    if (element) {
      element.style.height = 'auto';
    }
  }

  private scrollToBottom(): void {
    const element = this.thread?.nativeElement;

    if (element) {
      element.scrollTop = element.scrollHeight;
    }
  }
}
