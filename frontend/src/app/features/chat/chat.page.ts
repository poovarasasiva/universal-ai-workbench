import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterRenderEffect,
  computed,
  effect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Conversation, Message } from '../../core/conversation';
import { Session } from '../../core/session';
import { IconComponent } from '../../core/ui/icon';
import { BadgeComponent } from '../../core/ui/badge';
import { BrandMarkComponent } from '../../layout/brand';
import { ChatStatusComponent } from './chat-status';
import { ActivityTrailComponent } from './activity-trail';
import { stageFor } from './chat-stage';

/**
 * The assistant surface.
 *
 * Two things are kept apart here, and keeping them apart is the whole design.
 *
 * The **conversation** is what a person reads: their questions and the answers. Nothing else
 * belongs in it. A line like "thinking, a local model on CPU takes a few seconds" used to appear
 * as though the assistant had said it, which is both untrue and unreadable.
 *
 * The **execution** is what the platform did: which capabilities ran, whether they succeeded, and
 * what it cost. Genuinely useful, and shown - but beneath each answer rather than mixed into the
 * thread.
 *
 * The in-flight answer renders from Conversation.streamingText rather than from the thread, which
 * is what keeps streaming cheap: see appendToken there for why that matters.
 */
@Component({
  selector: 'app-chat',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    IconComponent,
    BadgeComponent,
    BrandMarkComponent,
    ChatStatusComponent,
    ActivityTrailComponent,
  ],
  template: `
    <div class="chat">
      <header class="chat-head">
        <div>
          <h1>Chat</h1>
          <p class="lede">Answers come from capabilities the assistant is permitted to call.</p>
        </div>

        @if (!conversation.isEmpty()) {
          <button
            class="secondary small"
            (click)="conversation.reset()"
            [disabled]="conversation.busy()"
          >
            <app-icon name="add" [size]="13" />
            New chat
          </button>
        }
      </header>

      <div class="thread" #thread>
        @if (conversation.isEmpty()) {
          <div class="welcome">
            <app-brand-mark [size]="40" />
            <h2>How can I help?</h2>
            <p class="dim">
              Ask about an order, a customer or an incident. The assistant looks the answer up
              rather than recalling it.
            </p>

            <div class="suggestions">
              @for (example of examples; track example) {
                <button class="suggestion" (click)="sendExample(example)">
                  <app-icon name="search" [size]="14" />
                  <span>{{ example }}</span>
                  <app-icon name="chevronRight" [size]="14" class="go" />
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
              <div class="avatar"><app-icon name="brand" [size]="14" /></div>

              <div class="body">
                @if (message.problem; as failure) {
                  <div class="notice error">
                    <app-icon name="failed" [size]="14" />
                    <div>
                      <strong>{{ failure.title }}</strong>
                      <div>{{ failure.detail }}</div>
                      @if (failure.code) {
                        <div class="mono code">{{ failure.code }}</div>
                      }
                    </div>
                  </div>
                } @else if (textFor(message); as text) {
                  <div class="answer">{{ text }}</div>

                  @for (warning of message.result?.warnings ?? []; track warning) {
                    <div class="notice warn">{{ warning }}</div>
                  }

                  @if (message.result; as answer) {
                    <div class="chips">
                      <span class="chip">
                        <app-icon name="pending" [size]="12" />
                        {{ (answer.durationMs / 1000).toFixed(1) }}s
                      </span>
                      <span class="chip">
                        <app-icon name="model" [size]="12" />
                        {{ answer.modelId }}
                      </span>

                      @if (message.activity !== undefined) {
                        <button class="chip toggle" (click)="toggle(message.id)">
                          <app-icon
                            [name]="isOpen(message.id) ? 'chevronDown' : 'chevronRight'"
                            [size]="12"
                          />
                          @if (message.activity.length === 0) {
                            No capability called
                          } @else {
                            {{ message.activity.length }}
                            {{ message.activity.length === 1 ? 'capability' : 'capabilities' }}
                          }
                        </button>
                      }
                    </div>
                  }

                  @if (isOpen(message.id)) {
                    <div class="audit">
                      @if ((message.activity ?? []).length === 0) {
                        <div class="notice warn">
                          <app-icon name="warning" [size]="14" />
                          <span>
                            Nothing was looked up. This answer came from the model itself rather
                            than from your data &mdash; treat any specific fact in it as
                            unverified.
                          </span>
                        </div>
                      } @else {
                        @for (entry of message.activity ?? []; track entry.timestampUtc) {
                          <div class="audit-row">
                            <app-icon name="capability" [size]="13" />
                            <span class="mono name">{{ entry.tool }}</span>
                            <app-badge [tone]="auditTone(entry.result)">
                              {{ entry.result }}
                            </app-badge>
                            @if (entry.reasonCode) {
                              <span class="mono dim">{{ entry.reasonCode }}</span>
                            }
                          </div>
                        }
                      }
                    </div>
                  }
                }

                @if (isStreaming(message) && !textFor(message)) {
                  <app-chat-status
                    [stage]="stage()"
                    [elapsed]="conversation.elapsed()"
                    (stopped)="conversation.cancel()"
                  />
                }

                @if (message.live.length > 0) {
                  <app-activity-trail
                    [items]="message.live"
                    [running]="isStreaming(message)"
                  />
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
            [disabled]="conversation.busy()"
            placeholder="Ask anything about your data"
            aria-label="Message"
          ></textarea>

          <button
            class="send icon-only"
            (click)="send()"
            [disabled]="!draft.trim() || conversation.busy()"
            aria-label="Send message"
          >
            @if (conversation.busy()) {
              <app-icon name="running" [size]="15" class="spin" />
            } @else {
              <app-icon name="send" [size]="15" />
            }
          </button>
        </div>

        <div class="composer-hint">
          <span class="dim">
            <strong>Enter</strong> to send &middot; <strong>Shift</strong> + <strong>Enter</strong>
            for a new line
          </span>
          <span class="dim">{{ tenant() }}</span>
        </div>
      </div>
    </div>
  `,
  styleUrl: './chat.page.css',
})
export class ChatPage {
  protected readonly conversation = inject(Conversation);
  private readonly session = inject(Session);

  private readonly thread = viewChild<ElementRef<HTMLDivElement>>('thread');
  private readonly input = viewChild<ElementRef<HTMLTextAreaElement>>('input');

  protected draft = '';
  private readonly open = signal<ReadonlySet<number>>(new Set());

  protected readonly examples = [
    'What is the status of order ORD-1001?',
    'Tell me about customer CUST-1001.',
    'Which customers have Logistics in their name?',
  ];

  /**
   * The current stage, derived from real events rather than from a timer. Computed, so it is
   * recalculated only when the activity it depends on actually changes.
   */
  protected readonly stage = computed(() => {
    const streamingId = this.conversation.streaming();
    const message = this.conversation.messages().find((entry) => entry.id === streamingId);

    return stageFor(message?.live ?? [], this.conversation.streamingText().length > 0);
  });

  /** Who the answer will be asked as. Useful in a product where tenant decides what is visible. */
  protected readonly tenant = computed(() => {
    const current = this.session.current();
    return current ? `${current.tenantId} · ${current.roles.join(', ')}` : '';
  });

  constructor() {
    // Follows the newest turn as it arrives. afterRenderEffect rather than effect + microtask:
    // the scroll has to happen after the DOM it is scrolling actually exists, which is precisely
    // what this phase is for - the microtask version was a guess that usually worked.
    afterRenderEffect(() => {
      // Reading these is what subscribes the effect: new messages, and each streamed frame.
      const count = this.conversation.messages().length;
      this.conversation.streamingText();

      if (count === 0) {
        return;
      }

      const element = this.thread()?.nativeElement;

      if (element) {
        element.scrollTop = element.scrollHeight;
      }
    });
  }

  /** The text to show: the live buffer for the answer in flight, the stored text for the rest. */
  protected textFor(message: Message): string {
    return this.isStreaming(message) ? this.conversation.streamingText() : message.text;
  }

  protected isStreaming(message: Message): boolean {
    return this.conversation.streaming() === message.id;
  }

  protected auditTone(result: string): 'success' | 'warning' | 'danger' {
    switch (result) {
      case 'succeeded':
        return 'success';
      case 'denied':
        return 'danger';
      default:
        return 'warning';
    }
  }

  protected isOpen(id: number): boolean {
    return this.open().has(id);
  }

  protected toggle(id: number): void {
    this.open.update((open) => {
      const next = new Set(open);

      if (!next.delete(id)) {
        next.add(id);
      }

      return next;
    });
  }

  protected onEnter(event: Event): void {
    const keyboard = event as KeyboardEvent;

    // Shift+Enter writes a newline; Enter alone sends. The other way round is the convention in a
    // form, and the wrong one in a conversation.
    if (keyboard.shiftKey) {
      return;
    }

    keyboard.preventDefault();
    void this.send();
  }

  protected sendExample(example: string): void {
    this.draft = example;
    void this.send();
  }

  protected async send(): Promise<void> {
    const text = this.draft;

    if (!text.trim() || this.conversation.busy()) {
      return;
    }

    // Cleared immediately, so the box is ready for the next question rather than holding one that
    // has already been sent.
    this.draft = '';
    this.resetHeight();

    await this.conversation.send(text);

    this.input()?.nativeElement.focus();
  }

  /** Grows the box with the text, to a ceiling, after which it scrolls. */
  protected autoGrow(): void {
    const element = this.input()?.nativeElement;

    if (!element) {
      return;
    }

    element.style.height = 'auto';
    element.style.height = `${Math.min(element.scrollHeight, 180)}px`;
  }

  private resetHeight(): void {
    const element = this.input()?.nativeElement;

    if (element) {
      element.style.height = 'auto';
    }
  }
}
