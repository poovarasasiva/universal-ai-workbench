import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { DocumentSummary } from '../../../core/api.types';
import { EmptyStateComponent } from '../../../shared/ui/empty-state';
import { FileBadge } from './file-badge';

@Component({
  selector: 'app-document-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, EmptyStateComponent, FileBadge],
  templateUrl: './document-list.html',
  styleUrl: './document-list.css',
})
export class DocumentList {
  readonly documents = input.required<readonly DocumentSummary[]>();
  readonly loading = input(false);
  readonly failed = input(false);
}
