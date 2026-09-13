import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import { GroundedAnswer, ProblemDetails } from '../core/api.types';
import { toProblem } from '../core/conversation';
import { Session } from '../core/session';

/**
 * Grounded question answering.
 *
 * Citations are shown with their **document version**, because that is what makes an answer
 * checkable. A citation to "Authentication Policy" is useless if the policy has been revised
 * twice since - the reader needs to know which revision was actually read.
 */
@Component({
  selector: 'app-knowledge',
  imports: [FormsModule],
  template: `
    <h1>Knowledge</h1>
    <p class="subtitle">
      Answers come only from indexed documents. When nothing clears the relevance threshold the
      model is never called at all, and the platform says so rather than filling the gap.
    </p>

    <div class="card">
      <div class="field">
        <textarea
          [(ngModel)]="question"
          placeholder="Why would API clients get 401 errors after a certificate rotation?"
          (keydown.control.enter)="ask()"
        ></textarea>
      </div>

      <div class="row">
        <button (click)="ask()" [disabled]="busy() || !question.trim()">
          {{ busy() ? 'Retrieving...' : 'Ask' }}
        </button>

        @for (example of examples; track example) {
          <button class="secondary" style="font-size:0.82rem" (click)="question = example">
            {{ example }}
          </button>
        }
      </div>
    </div>

    @if (problem(); as failure) {
      <div class="notice error">
        <strong>{{ failure.title }}</strong>
        <div>{{ failure.detail }}</div>
      </div>
    }

    @if (answer(); as grounded) {
      <div class="card">
        <div class="card-head">
          <strong>Answer</strong>
          <span class="badge" [class.ok]="grounded.grounded" [class.warn]="!grounded.grounded">
            {{ grounded.grounded ? 'grounded' : 'no supporting evidence' }}
          </span>
        </div>

        <div class="answer">{{ grounded.answer }}</div>

        @for (warning of grounded.warnings; track warning) {
          <div class="notice">{{ warning }}</div>
        }

        @if (grounded.citations.length > 0) {
          <h2>Sources</h2>
          @for (citation of grounded.citations; track citation.index) {
            <div class="citation">
              <div>
                <span class="name">[{{ citation.index }}] {{ citation.documentName }}</span>
                <span class="dim"> &middot; version {{ citation.documentVersion }}</span>
              </div>
              <div class="dim" style="margin-top:0.2rem">{{ citation.excerpt }}</div>
            </div>
          }
        } @else if (grounded.grounded) {
          <div class="notice">
            The answer cited no source, so nothing in it can be checked against a document.
          </div>
        }

        <div class="meta">
          <span>{{ (grounded.durationMs / 1000).toFixed(1) }}s</span>
          <span class="mono">{{ grounded.correlationId }}</span>
        </div>
      </div>
    }

    @if (session.has('document.write')) {
      <h2>Add a document</h2>
      <p class="subtitle" style="margin-bottom:0.75rem">
        Uploading content under a name that already exists creates a new version rather than
        overwriting. The previous version is retained but excluded from retrieval, so an answer
        cannot cite a superseded policy while still looking well-grounded.
      </p>

      <div class="card">
        <div class="field">
          <label for="doc-name">Name</label>
          <input id="doc-name" [(ngModel)]="documentName" placeholder="Refund Policy" />
        </div>

        <div class="field">
          <label for="doc-content">Content</label>
          <textarea id="doc-content" [(ngModel)]="documentContent" style="min-height:7rem"></textarea>
        </div>

        <button
          (click)="index()"
          [disabled]="indexing() || !documentName.trim() || !documentContent.trim()"
        >
          {{ indexing() ? 'Indexing...' : 'Index document' }}
        </button>

        @if (indexResult()) {
          <div class="notice info">{{ indexResult() }}</div>
        }
      </div>
    }
  `,
})
export class KnowledgePage {
  private readonly api = inject(WorkbenchApi);
  protected readonly session = inject(Session);

  protected question = '';
  protected documentName = '';
  protected documentContent = '';

  protected readonly busy = signal(false);
  protected readonly indexing = signal(false);
  protected readonly answer = signal<GroundedAnswer | null>(null);
  protected readonly problem = signal<ProblemDetails | null>(null);
  protected readonly indexResult = signal<string | null>(null);

  protected readonly examples = [
    'How long are client certificates valid for?',
    'How quickly must a critical incident be escalated?',
  ];

  protected async ask(): Promise<void> {
    if (!this.question.trim() || this.busy()) {
      return;
    }

    this.busy.set(true);
    this.problem.set(null);
    this.answer.set(null);

    try {
      this.answer.set(await firstValueFrom(this.api.ask(this.question)));
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async index(): Promise<void> {
    this.indexing.set(true);
    this.indexResult.set(null);

    try {
      const result = (await firstValueFrom(
        this.api.indexDocument(this.documentName, this.documentContent),
      )) as { version: number; chunkCount: number; alreadyIndexed: boolean };

      this.indexResult.set(
        result.alreadyIndexed
          ? 'Identical content was already indexed, so no new version was created.'
          : `Indexed as version ${result.version} in ${result.chunkCount} chunk(s).`,
      );

      this.documentContent = '';
    } catch (error: unknown) {
      this.indexResult.set(toProblem(error).detail ?? 'Indexing failed.');
    } finally {
      this.indexing.set(false);
    }
  }
}
