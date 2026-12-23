import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { HttpEventType } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../../core/workbench.api';
import { DocumentFormats, UploadResult } from '../../../core/api.types';
import { toProblem } from '../../../core/problem';
import { fileSize, megabytes, rejectionReason } from '../upload-rules';
import { IconComponent } from '../../../shared/ui/icon';
import { FileBadge } from './file-badge';

/**
 * One file's journey, which is deliberately more than "uploading" and "done".
 *
 * A file is transferred, and then it is parsed, chunked, embedded and indexed - and the second
 * part takes far longer than the first on a local embedding model. A progress bar that reaches
 * 100% and then sits there for thirty seconds reads as a hang, so the transfer and the processing
 * are shown as distinct states.
 */
type Stage = 'queued' | 'uploading' | 'processing' | 'done' | 'failed';

interface Upload {
  readonly id: number;
  readonly file: File;
  stage: Stage;
  /** 0-100 for the transfer only. Processing has no measurable progress to report. */
  percent: number;
  result?: UploadResult;
  error?: string;
}

/**
 * Document upload.
 *
 * Files are uploaded one at a time rather than in parallel. Each one occupies the embedding model
 * for the whole of its indexing, so sending four at once does not make them finish sooner - it
 * makes all four slow and the progress display meaningless.
 */
@Component({
  selector: 'app-document-upload',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, FileBadge],
  templateUrl: './document-upload.html',
  styleUrl: './document-upload.css',
})
export class DocumentUpload {
  private readonly api = inject(WorkbenchApi);

  /** Raised when a file finishes indexing, so the page can refresh its document list. */
  readonly indexed = output<UploadResult>();

  protected readonly formats = signal<DocumentFormats | null>(null);
  protected readonly uploads = signal<Upload[]>([]);
  protected readonly dragging = signal(false);
  protected readonly busy = signal(false);

  /** Exposed for the template, which can only call members. Aliases, not wrappers. */
  protected readonly megabytes = megabytes;
  protected readonly fileSize = fileSize;

  private nextId = 1;
  /** Counts nested dragenter/dragleave pairs; see onDragLeave. */
  private dragDepth = 0;

  constructor() {
    // Asked rather than hard-coded: the accepted list and the size ceiling are the server's to
    // decide, and a UI that disagrees either rejects a file the server would take or accepts one
    // it will refuse after the upload.
    firstValueFrom(this.api.documentFormats())
      .then((formats) => this.formats.set(formats))
      .catch(() => this.formats.set(null));
  }

  protected extensionList(formats: DocumentFormats): string {
    return formats.extensions.join(', ');
  }

  protected acceptAttribute(): string {
    return this.formats()?.extensions.join(',') ?? '';
  }

  protected onDragOver(event: DragEvent): void {
    event.preventDefault();
    this.dragDepth++;
    this.dragging.set(true);
  }

  protected onDragLeave(event: DragEvent): void {
    event.preventDefault();

    // Dragging across a child element fires dragleave on the parent, so a naive handler makes the
    // zone flicker. Counting enter/leave pairs means it only clears when the pointer has really
    // left.
    this.dragDepth = Math.max(0, this.dragDepth - 1);

    if (this.dragDepth === 0) {
      this.dragging.set(false);
    }
  }

  protected onDrop(event: DragEvent): void {
    event.preventDefault();
    this.dragDepth = 0;
    this.dragging.set(false);

    const files = Array.from(event.dataTransfer?.files ?? []);

    if (files.length > 0) {
      void this.enqueue(files);
    }
  }

  protected onPicked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);

    // Cleared so choosing the same file twice in a row still raises a change event.
    input.value = '';

    if (files.length > 0) {
      void this.enqueue(files);
    }
  }

  protected clear(): void {
    this.uploads.set([]);
  }

  private async enqueue(files: File[]): Promise<void> {
    const rejected: Upload[] = [];
    const accepted: Upload[] = [];

    for (const file of files) {
      const upload: Upload = { id: this.nextId++, file, stage: 'queued', percent: 0 };
      const problem = rejectionReason(file, this.formats());

      if (problem) {
        // Refused here rather than after the bytes have crossed the network. The server checks
        // again and is the authority; this only avoids spending a minute to be told no.
        upload.stage = 'failed';
        upload.error = problem;
        rejected.push(upload);
      } else {
        accepted.push(upload);
      }
    }

    this.uploads.update((list) => [...list, ...rejected, ...accepted]);

    if (this.busy()) {
      return;
    }

    this.busy.set(true);

    try {
      // Sequential: each file occupies the embedding model for its whole indexing, so uploading
      // four at once finishes no sooner and makes every progress bar meaningless.
      for (const upload of accepted) {
        await this.upload(upload);
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** Local checks that mirror the server's, to fail fast rather than fail late. */
  private async upload(upload: Upload): Promise<void> {
    this.patch(upload.id, (u) => {
      u.stage = 'uploading';
      u.percent = 0;
    });

    return new Promise<void>((resolve) => {
      this.api.uploadDocument(upload.file).subscribe({
        next: (event) => {
          if (event.type === HttpEventType.UploadProgress && event.total) {
            const percent = Math.round((event.loaded / event.total) * 100);

            this.patch(upload.id, (u) => {
              u.percent = percent;
              // The transfer finishing is not the job finishing: the server still has to parse,
              // chunk and embed. Switching state here is what stops a full bar looking stuck.
              u.stage = percent >= 100 ? 'processing' : 'uploading';
            });
          }

          if (event.type === HttpEventType.Response && event.body) {
            this.patch(upload.id, (u) => {
              u.stage = 'done';
              u.percent = 100;
              u.result = event.body!;
            });

            this.indexed.emit(event.body);
          }
        },
        error: (error: unknown) => {
          const problem = toProblem(error);

          this.patch(upload.id, (u) => {
            u.stage = 'failed';
            u.error = problem.detail ?? problem.title ?? 'The upload failed.';
          });

          // Resolved rather than rejected: one bad file must not abandon the rest of the queue.
          resolve();
        },
        complete: () => resolve(),
      });
    });
  }

  private patch(id: number, change: (upload: Upload) => void): void {
    this.uploads.update((list) =>
      list.map((upload) => {
        if (upload.id !== id) {
          return upload;
        }

        const copy = { ...upload };
        change(copy);
        return copy;
      }),
    );
  }
}
