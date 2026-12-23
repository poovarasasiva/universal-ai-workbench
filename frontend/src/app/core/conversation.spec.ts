import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { throwError } from 'rxjs';
import { Conversation } from './conversation';
import { ChatStream, StreamHandlers } from './chat-stream';
import { WorkbenchApi } from './workbench.api';

/**
 * The conversation, and specifically the streaming path.
 *
 * This is the hot path of the application and the place a real performance bug lived: every token
 * used to rewrite the whole message array, so the chat got slower the longer the conversation got.
 * The tests below pin the behaviour that fix depends on - text is buffered, updates are coalesced,
 * and nothing is lost on any exit path.
 *
 * The exit paths matter most. Committing buffered text only on success would silently discard the
 * half-answer of a cancelled or failed turn, and that is exactly the kind of bug that never shows
 * up in a happy-path demo.
 */
describe('Conversation', () => {
  /** Drives the handlers by hand, so a test controls exactly when tokens arrive. */
  class FakeStream {
    handlers?: StreamHandlers;
    resolve?: () => void;
    reject?: (error: unknown) => void;

    /** The thread id the caller sent, so a test can assert the chat continues one. */
    sentConversationId: string | null | undefined;

    send(
      _message: string,
      _history: unknown[],
      conversationId: string | null,
      handlers: StreamHandlers,
      _signal?: AbortSignal,
    ): Promise<void> {
      this.handlers = handlers;
      this.sentConversationId = conversationId;

      return new Promise<void>((resolve, reject) => {
        this.resolve = resolve;
        this.reject = reject;
      });
    }
  }

  let stream: FakeStream;
  let conversation: Conversation;

  /**
   * Waits until the turn is actually finished.
   *
   * Polls the condition rather than counting ticks. The tail of send() awaits the audit read, so
   * how many microtasks it takes depends on the fake's shape - and a test that guesses the number
   * breaks whenever that changes, for reasons that have nothing to do with what it is testing.
   */
  const settle = async (): Promise<void> => {
    for (let attempt = 0; attempt < 50 && conversation.busy(); attempt++) {
      await nextFrame();
      await Promise.resolve();
    }
  };


  beforeEach(() => {
    stream = new FakeStream();

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: ChatStream, useValue: stream },
        // The audit read is a detail of finishing a turn and needs admin.manage; a rejection here
        // is the normal case for most callers and must not break the answer.
        //
        // It must actually reject rather than hang. This was `{ subscribe: () => {} }`, which
        // never emits and never completes, so firstValueFrom never settled and a turn never
        // reached its finally - meaning `busy` stayed true for ever and no test could assert on a
        // finished turn. A fake that hangs is not a fake of a failure.
        {
          provide: WorkbenchApi,
          useValue: { audit: () => throwError(() => new Error('needs admin.manage')) },
        },
      ],
    });

    conversation = TestBed.inject(Conversation);
  });

  /** Lets queued animation frames run, which is when buffered tokens are flushed. */
  const nextFrame = () => new Promise((resolve) => requestAnimationFrame(() => resolve(null)));

  it('shows the question immediately, before any answer exists', () => {
    void conversation.send('What is the status of ORD-1001?');

    const messages = conversation.messages();

    expect(messages).toHaveLength(2);
    expect(messages[0].role).toBe('user');
    expect(messages[0].text).toBe('What is the status of ORD-1001?');
    expect(messages[1].role).toBe('assistant');
    expect(messages[1].text).toBe('');
  });

  it('streams tokens into its own signal, not into the thread', async () => {
    // The point of the fix: appending a token must not touch the message array at all, because
    // rewriting it per token is what made a long conversation slow.
    void conversation.send('hello');

    const before = conversation.messages();

    stream.handlers?.onToken('The order ');
    stream.handlers?.onToken('is delivered.');
    await nextFrame();

    expect(conversation.streamingText()).toBe('The order is delivered.');

    // Same array instance: the thread was never rebuilt.
    expect(conversation.messages()).toBe(before);
  });

  it('coalesces a burst of tokens into a single update', async () => {
    void conversation.send('hello');

    let updates = 0;
    const stop = TestBed.runInInjectionContext(() => {
      // Counting how often the rendered value actually changes. Twenty tokens inside one frame
      // should produce one update, not twenty.
      let last = '';
      const interval = setInterval(() => {
        const now = conversation.streamingText();
        if (now !== last) {
          last = now;
          updates += 1;
        }
      }, 0);

      return () => clearInterval(interval);
    });

    for (let i = 0; i < 20; i++) {
      stream.handlers?.onToken('x');
    }

    await nextFrame();
    await nextFrame();
    stop();

    expect(conversation.streamingText()).toBe('x'.repeat(20));
    expect(updates).toBeLessThanOrEqual(2);
  });

  it('stops an answer that is repeating itself, keeping one copy and saying why', async () => {
    void conversation.send('Where is my order?');
    stream.handlers!.onToken('The order has been delivered by DHL. '.repeat(5));
    await nextFrame();
    stream.handlers!.onToken('More of the same');
    stream.resolve!();
    await settle();

    const answer = conversation.messages()[1];
    expect(answer.text).toBe('The order has been delivered by DHL.');
    expect(answer.notice).toContain('repeating');
  });

  it('adopts the thread the server opened, and continues it on the next turn', async () => {
    // Before this, history was whatever the tab happened to be holding: it did not survive a
    // refresh and could not be continued anywhere else. The server owns the thread now, and the
    // client's job is only to say which one it is on.
    void conversation.send('first question');

    expect(stream.sentConversationId).toBeNull();

    stream.handlers?.onToken('an answer');
    stream.handlers?.onDone('corr-1', 'thread-7');
    stream.resolve?.();

    // Let the turn unwind completely. A second send() while the first is still in flight is
    // refused by design, so asserting before busy clears would test the guard rather than the
    // thread.
    await settle();

    expect(conversation.conversationId()).toBe('thread-7');
    expect(conversation.busy()).toBe(false);

    void conversation.send('follow-up');

    expect(stream.sentConversationId).toBe('thread-7');
  });

  it('starts a new thread when the conversation is reset', async () => {
    // "New chat" has to mean it. Keeping the id would append the next question to the thread the
    // user just asked to leave.
    void conversation.send('hello');

    stream.handlers?.onDone('corr-1', 'thread-7');
    stream.resolve?.();
    await settle();

    expect(conversation.conversationId()).toBe('thread-7');

    conversation.reset();

    expect(conversation.conversationId()).toBeNull();
  });

  it('keeps working when the server reports no thread', async () => {
    // Conversations can be switched off in a deployment. The chat must still work, using the
    // local turns exactly as it did before threads existed.
    void conversation.send('hello');

    stream.handlers?.onToken('an answer');
    stream.handlers?.onDone('corr-1', null);
    stream.resolve?.();

    await Promise.resolve();
    await nextFrame();
    await Promise.resolve();

    expect(conversation.conversationId()).toBeNull();
    expect(conversation.messages()[1].text).toBe('an answer');
  });

  it('commits the streamed text into the thread when the turn finishes', async () => {
    void conversation.send('hello');

    stream.handlers?.onToken('Delivered on 27 August.');
    stream.handlers?.onDone('corr-1', null);
    stream.resolve?.();

    await Promise.resolve();
    await nextFrame();
    await Promise.resolve();

    const assistant = conversation.messages()[1];

    expect(assistant.text).toBe('Delivered on 27 August.');
    expect(conversation.streamingText()).toBe('');
    expect(conversation.streaming()).toBeNull();
  });

  it('keeps what had already arrived when a turn is cancelled', async () => {
    // A cancelled answer is a partial answer, not a lost one. Committing only on success would
    // throw away text the user had already read on screen.
    void conversation.send('hello');

    stream.handlers?.onToken('The order is ');
    stream.reject?.(new DOMException('aborted', 'AbortError'));

    await Promise.resolve();
    await nextFrame();
    await Promise.resolve();

    expect(conversation.messages()[1].text).toBe('The order is ');
  });

  it('keeps what had already arrived when a turn fails midway', async () => {
    void conversation.send('hello');

    stream.handlers?.onToken('Partial answer');
    stream.handlers?.onError('model.unavailable', 'The model went away.');
    stream.resolve?.();

    await Promise.resolve();
    await nextFrame();
    await Promise.resolve();

    const assistant = conversation.messages()[1];

    expect(assistant.text).toBe('Partial answer');
    expect(assistant.problem?.code).toBe('model.unavailable');
  });

  it('records activity against the answer as it happens', async () => {
    void conversation.send('hello');

    stream.handlers?.onActivity({
      id: 'a1',
      kind: 'capability',
      status: 'started',
      label: 'get_order_status',
      detail: null,
      durationMs: null,
      at: new Date().toISOString(),
    });

    await Promise.resolve();

    expect(conversation.messages()[1].live).toHaveLength(1);
    expect(conversation.messages()[1].live[0].status).toBe('started');
  });

  it('replaces a step with its outcome rather than listing it twice', async () => {
    // Start and finish share an id. Appending both would fill the trail with pairs.
    void conversation.send('hello');

    const base = {
      id: 'a1',
      kind: 'capability' as const,
      label: 'get_order_status',
      detail: null,
      at: new Date().toISOString(),
    };

    stream.handlers?.onActivity({ ...base, status: 'started', durationMs: null });
    stream.handlers?.onActivity({ ...base, status: 'succeeded', durationMs: 42 });

    await Promise.resolve();

    const live = conversation.messages()[1].live;

    expect(live).toHaveLength(1);
    expect(live[0].status).toBe('succeeded');
    expect(live[0].durationMs).toBe(42);
  });

  it('refuses to send while a turn is already in flight', () => {
    void conversation.send('first');
    void conversation.send('second');

    // Two messages, not four: the second call was ignored rather than interleaving two answers
    // into one thread.
    expect(conversation.messages()).toHaveLength(2);
  });

  it('ignores an empty message', () => {
    void conversation.send('   ');

    expect(conversation.messages()).toHaveLength(0);
  });

  describe('history', () => {
    it('excludes failed turns, which have no answer to learn from', async () => {
      void conversation.send('first');

      stream.handlers?.onError('boom', 'failed');
      stream.resolve?.();
      await Promise.resolve();
      await nextFrame();
      await Promise.resolve();

      // The user's question survives; the empty assistant turn does not.
      const history = conversation.history();

      expect(history.every((turn) => turn.text.trim().length > 0)).toBe(true);
    });
  });
});
