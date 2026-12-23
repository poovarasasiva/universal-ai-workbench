import {
  ChangeDetectionStrategy,
  Component,
  input,
  linkedSignal,
  output,
} from '@angular/core';
import { DocumentSummary } from '../../../core/api.types';
import { IconComponent } from '../../../shared/ui/icon';
import { AddDocuments } from './add-documents';
import { DocumentList } from './document-list';

/** The document library: what is indexed, and how to add more, in one panel. */
@Component({
  selector: 'app-library-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, AddDocuments, DocumentList],
  template: `
    <header>
      @if (view() === 'list') {
        <h2>Documents <span class="count">{{ documents().length }}</span></h2>
      } @else {
        @if (canRead()) {
          <button type="button" class="subtle small" (click)="view.set('list')">
            <app-icon name="back" [size]="14" /> Documents
          </button>
        }
        <h2>Add a document</h2>
      }

      <span class="actions">
        @if (canRead()) {
          <button
            type="button"
            class="subtle small icon-only"
            aria-label="Refresh documents"
            [disabled]="loading()"
            (click)="refresh.emit()"
          >
            <app-icon name="refresh" [size]="14" [class.spin]="loading()" />
          </button>
        }
        @if (canWrite() && view() === 'list') {
          <button type="button" class="small" (click)="view.set('add')">
            <app-icon name="add" [size]="14" /> Add document
          </button>
        }
      </span>
    </header>

    <div class="body">
      @if (canRead()) {
        <app-document-list
          [hidden]="view() !== 'list'"
          [documents]="documents()"
          [loading]="loading()"
          [failed]="failed()"
        />
      }
      @if (canWrite() && view() === 'list') {
        <button type="button" class="plain invite" (click)="view.set('add')">
          <app-icon name="upload" [size]="18" />
          <span>
            <strong>Try it with your own document</strong>
            Drop a file or paste some text, then ask a question about it.
          </span>
          <app-icon name="arrowRight" [size]="15" />
        </button>
      }
      @if (canWrite()) {
        <app-add-documents [hidden]="view() !== 'add'" (indexed)="refresh.emit()" />
      }
    </div>
  `,
  styles: `
    :host {
      display: flex;
      flex-direction: column;
      min-height: 0;
    }
    header {
      display: flex;
      align-items: center;
      gap: var(--s2);
      min-height: 52px;
      padding: var(--s2) var(--s3);
      border-bottom: 1px solid var(--border);
    }
    h2 {
      margin: 0;
      font-size: 14px;
    }
    .actions {
      display: flex;
      align-items: center;
      gap: var(--s2);
      margin-left: auto;
    }
    .count {
      margin-left: 4px;
      color: var(--text-subtlest);
      font-size: 12px;
    }
    .invite {
      display: flex;
      align-items: center;
      gap: var(--s3);
      width: 100%;
      margin-top: var(--s3);
      padding: var(--s3) var(--s4);
      border: 1px dashed var(--accent);
      border-radius: var(--radius-lg);
      background: var(--accent-subtle);
      color: var(--accent-text);
      text-align: left;
    }
    .invite span {
      flex: 1;
      color: var(--text-subtle);
      font-size: 12px;
    }
    .invite strong {
      display: block;
      color: var(--text);
      font-size: 13px;
    }
    .body {
      flex: 1;
      min-height: 0;
      padding: var(--s3);
      overflow-y: auto;
    }
    app-document-list,
    app-add-documents {
      display: block;
    }
    [hidden] {
      display: none;
    }
  `,
})
export class LibraryPanel {
  readonly documents = input.required<readonly DocumentSummary[]>();
  readonly loading = input(false);
  readonly failed = input(false);
  readonly canRead = input(false);
  readonly canWrite = input(false);
  readonly refresh = output<void>();

  protected readonly view = linkedSignal<'list' | 'add'>(() => (this.canRead() ? 'list' : 'add'));
}
