import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import { AuditEntry, ChatResult, ProblemDetails } from '../core/api.types';

/**
 * The assistant surface.
 *
 * The design choice worth noting is that this shows **which capabilities ran**, read from the
 * audit trail after each answer. An answer about business data with no tool call behind it was
 * produced by the model rather than the system, and there is no way to tell those apart from the
 * prose - both read fluently. Showing the tool calls makes the difference visible.
 */
@Component({
  selector: 'app-chat',
  imports: [FormsModule],
  template: `
    <h1>Chat</h1>
    <p class="subtitle">
      The assistant answers from capabilities it is permitted to call. Tool calls are shown beneath
      each answer, because an answer with none behind it came from the model rather than from your
      data.
    </p>

    <div class="card">
      <div class="field">
        <textarea
          [(ngModel)]="message"
          placeholder="What is the status of order ORD-1001?"
          (keydown.control.enter)="send()"
        ></textarea>
      </div>

      <div class="row">
        <button (click)="send()" [disabled]="busy() || !message.trim()">
          {{ busy() ? 'Thinking...' : 'Send' }}
        </button>
        <span class="dim" style="font-size:0.82rem">Ctrl+Enter</span>

        @if (busy()) {
          <span class="dim" style="font-size:0.82rem">
            A local model on CPU takes a few seconds; the first call after a restart loads it.
          </span>
        }
      </div>

      <div class="row" style="margin-top:0.75rem">
        @for (example of examples; track example) {
          <button class="secondary" style="font-size:0.82rem" (click)="use(example)">
            {{ example }}
          </button>
        }
      </div>
    </div>

    @if (problem(); as failure) {
      <div class="notice error">
        <strong>{{ failure.title }}</strong>
        <div>{{ failure.detail }}</div>
        @if (failure.code) {
          <div class="mono dim" style="margin-top:0.3rem">{{ failure.code }}</div>
        }
      </div>
    }

    @if (result(); as answer) {
      <div class="card">
        <div class="answer">{{ answer.answer }}</div>

        @for (warning of answer.warnings; track warning) {
          <div class="notice">{{ warning }}</div>
        }

        <div class="meta">
          <span>model {{ answer.modelId }}</span>
          <span>{{ (answer.durationMs / 1000).toFixed(1) }}s</span>
          @if (answer.inputTokens !== null) {
            <span>{{ answer.inputTokens }} in / {{ answer.outputTokens }} out</span>
          }
          <span class="mono">{{ answer.correlationId }}</span>
        </div>
      </div>

      <h2>What ran</h2>
      @if (tools().length === 0) {
        <div class="notice">
          No capability was called. This answer came from the model itself, not from your data
          &mdash; treat any specific fact in it as unverified.
        </div>
      } @else {
        <div class="card">
          <table>
            <thead>
              <tr>
                <th>Capability</th>
                <th>Risk</th>
                <th>Outcome</th>
              </tr>
            </thead>
            <tbody>
              @for (entry of tools(); track entry.timestampUtc) {
                <tr>
                  <td class="mono">{{ entry.tool }}</td>
                  <td>{{ entry.risk }}</td>
                  <td>
                    <span class="badge" [class.ok]="entry.result === 'succeeded'"
                                        [class.danger]="entry.result === 'denied'"
                                        [class.warn]="entry.result === 'failed'">
                      {{ entry.result }}
                    </span>
                    @if (entry.reasonCode) {
                      <span class="dim mono" style="margin-left:0.4rem">{{ entry.reasonCode }}</span>
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    }
  `,
})
export class ChatPage {
  private readonly api = inject(WorkbenchApi);

  protected message = '';
  protected readonly busy = signal(false);
  protected readonly result = signal<ChatResult | null>(null);
  protected readonly tools = signal<AuditEntry[]>([]);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected readonly examples = [
    'What is the status of order ORD-1001?',
    'Tell me about customer CUST-1001.',
    'Which customers have Logistics in their name?',
  ];

  protected use(example: string): void {
    this.message = example;
  }

  protected async send(): Promise<void> {
    if (!this.message.trim() || this.busy()) {
      return;
    }

    this.busy.set(true);
    this.problem.set(null);
    this.result.set(null);
    this.tools.set([]);

    try {
      const answer = await firstValueFrom(this.api.chat(this.message));
      this.result.set(answer);

      // Asked after the answer, and scoped to its correlation id, so what is shown is the
      // system's own record of what executed rather than anything inferred from the text.
      try {
        const audit = await firstValueFrom(this.api.audit(answer.correlationId));
        this.tools.set(audit.entries.filter((entry) => entry.tool));
      } catch {
        // Reading the audit trail needs admin.manage. A caller without it still gets the answer;
        // they simply do not get the provenance panel.
        this.tools.set([]);
      }
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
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
