import { ChangeDetectionStrategy, Component, output, signal } from '@angular/core';
import { IconComponent } from '../../../shared/ui/icon';
import { DocumentUpload } from './document-upload';
import { PasteText } from './paste-text';

/** Two ways in. Both stay alive so switching tabs loses nothing. */
@Component({
  selector: 'app-add-documents',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, DocumentUpload, PasteText],
  template: `
    <div class="tabs" role="tablist">
      <button
        type="button"
        class="plain"
        role="tab"
        [attr.aria-selected]="tab() === 'file'"
        (click)="tab.set('file')"
      >
        <app-icon name="upload" [size]="13" /> Upload a file
      </button>
      <button
        type="button"
        class="plain"
        role="tab"
        [attr.aria-selected]="tab() === 'text'"
        (click)="tab.set('text')"
      >
        <app-icon name="document" [size]="13" /> Paste text
      </button>
    </div>

    <app-document-upload [hidden]="tab() !== 'file'" (indexed)="indexed.emit()" />
    <app-paste-text [hidden]="tab() !== 'text'" (indexed)="indexed.emit()" />

    <p class="hint">The same name again creates a new version; older ones are no longer cited.</p>
  `,
  styles: `
    .tabs {
      display: inline-flex;
      gap: 2px;
      margin-bottom: var(--s3);
      padding: 3px;
      border-radius: var(--radius);
      background: var(--surface-sunken);
    }
    .tabs button {
      display: flex;
      align-items: center;
      gap: 5px;
      padding: 4px 10px;
      color: var(--text-subtle);
      font-size: 12px;
      font-weight: 600;
    }
    .tabs button[aria-selected='true'] {
      background: var(--surface-raised);
      color: var(--text);
      box-shadow: var(--shadow-raised);
    }
    [hidden] {
      display: none;
    }
    .hint {
      margin: var(--s3) 0 0;
      color: var(--text-subtlest);
      font-size: 12px;
    }
  `,
})
export class AddDocuments {
  readonly indexed = output<void>();

  protected readonly tab = signal<'file' | 'text'>('file');
}
