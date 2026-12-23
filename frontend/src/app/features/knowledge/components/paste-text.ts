import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../../core/problem';
import { WorkbenchApi } from '../../../core/workbench.api';

/** Indexes text typed or pasted straight into the page. */
@Component({
  selector: 'app-paste-text',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="field">
      <label for="doc-name">Name</label>
      <input
        id="doc-name"
        placeholder="Refund Policy"
        [value]="name()"
        (input)="name.set($any($event.target).value)"
      />
    </div>

    <div class="field">
      <label for="doc-content">Content</label>
      <textarea
        id="doc-content"
        rows="4"
        placeholder="Paste the text here"
        [value]="content()"
        (input)="content.set($any($event.target).value)"
      ></textarea>
    </div>

    <button
      type="button"
      [disabled]="busy() || !name().trim() || !content().trim()"
      (click)="index()"
    >
      {{ busy() ? 'Indexing…' : 'Index document' }}
    </button>

    @if (result()) {
      <div class="notice info" role="status">{{ result() }}</div>
    }
  `,
})
export class PasteText {
  private readonly api = inject(WorkbenchApi);

  readonly indexed = output<void>();

  protected readonly name = signal('');
  protected readonly content = signal('');
  protected readonly busy = signal(false);
  protected readonly result = signal<string | null>(null);

  protected async index(): Promise<void> {
    this.busy.set(true);
    this.result.set(null);

    try {
      const result = (await firstValueFrom(
        this.api.indexDocument(this.name(), this.content()),
      )) as { version: number; chunkCount: number; alreadyIndexed: boolean };

      this.result.set(
        result.alreadyIndexed
          ? 'Identical content was already indexed, so no new version was created.'
          : `Indexed as version ${result.version} in ${result.chunkCount} chunk(s).`,
      );
      this.content.set('');
      this.indexed.emit();
    } catch (error: unknown) {
      this.result.set(toProblem(error).detail ?? 'Indexing failed.');
    } finally {
      this.busy.set(false);
    }
  }
}
