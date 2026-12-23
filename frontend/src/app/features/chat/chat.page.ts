import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  afterRenderEffect,
  computed,
  inject,
  viewChild,
} from '@angular/core';
import { Conversation, Message } from '../../core/conversation';
import { IconComponent } from '../../shared/ui/icon';
import { PageHeaderComponent } from '../../shared/ui/page-header';
import { stageFor } from './chat-stage';
import { AssistantTurn } from './components/assistant-turn';
import { ChatComposer } from './components/chat-composer';
import { ChatWelcome } from './components/chat-welcome';

/** How close to the bottom still counts as "following the answer". */
const FOLLOW_PX = 80;

/**
 * The assistant surface. The thread holds what a person reads; what the platform did sits,
 * folded, beneath each answer.
 */
@Component({
  selector: 'app-chat',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, PageHeaderComponent, AssistantTurn, ChatComposer, ChatWelcome],
  templateUrl: './chat.page.html',
  styleUrl: './chat.page.css',
})
export class ChatPage {
  protected readonly conversation = inject(Conversation);

  private readonly thread = viewChild.required<ElementRef<HTMLElement>>('thread');
  private readonly flow = viewChild.required<ElementRef<HTMLElement>>('flow');
  private readonly composer = viewChild.required(ChatComposer);

  private following = true;

  /** Derived from real events, never from a timer. */
  protected readonly stage = computed(() => {
    const streamingId = this.conversation.streaming();
    const message = this.conversation.messages().find((entry) => entry.id === streamingId);

    return stageFor(message?.live ?? [], this.conversation.streamingText().length > 0);
  });

  constructor() {
    const destroy = inject(DestroyRef);

    // A new turn always scrolls into view.
    afterRenderEffect(() => {
      if (this.conversation.messages().length > 0) {
        this.following = true;
        this.scrollToEnd();
      }
    });

    // Text types out after it arrives, so follow the height of the thread rather than the tokens.
    afterNextRender(() => {
      if (typeof ResizeObserver !== 'function') {
        return;
      }

      const observer = new ResizeObserver(() => {
        if (this.following && !this.conversation.isEmpty()) {
          this.scrollToEnd();
        }
      });
      observer.observe(this.flow().nativeElement);
      destroy.onDestroy(() => observer.disconnect());
    });
  }

  protected isStreaming(message: Message): boolean {
    return this.conversation.streaming() === message.id;
  }

  protected textFor(message: Message): string {
    return this.isStreaming(message) ? this.conversation.streamingText() : message.text;
  }

  /** Scrolling up to read stops the following; returning to the bottom resumes it. */
  protected onScroll(): void {
    const element = this.thread().nativeElement;
    this.following = element.scrollHeight - element.scrollTop - element.clientHeight < FOLLOW_PX;
  }

  protected async send(text: string): Promise<void> {
    await this.conversation.send(text);
    this.composer().focus();
  }

  private scrollToEnd(): void {
    const element = this.thread().nativeElement;
    element.scrollTop = element.scrollHeight;
  }
}
