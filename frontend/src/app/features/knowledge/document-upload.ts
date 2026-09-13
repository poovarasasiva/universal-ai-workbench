import { Component, inject, output, signal } from '@angular/core';
import { HttpEventType } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { DocumentFormats, UploadResult } from '../../core/api.types';
import { toProblem } from '../../core/conversation';
import { IconComponent } from '../../core/ui/icon';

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
  standalone: true,
  imports: [IconComponent],
  template: `
    <div
      class="dropzone"
      [class.over]="dragging()"
      (dragover)="onDragOver($event)"
      (dragleave)="onDragLeave($event)"
      (drop)="onDrop($event)"
      (click)="picker.click()"
      (keydown.enter)="picker.click()"
      (keydown.space)="picker.click()"
      tabindex="0"
      role="button"
      [attr.aria-label]="'Upload a document. Drag files here or press Enter to browse.'"
    >
      <div class="dropzone-mark"><app-icon name="upload" [size]="22" /></div>

      <div class="dropzone-text">
        <strong>Drag files here, or click to browse</strong>
        @if (formats(); as f) {
          <span class="dim">
            {{ extensionList(f) }} &middot; up to {{ megabytes(f.maxUploadBytes) }} MB each
          </span>
        } @else {
          <span class="dim">Checking what this deployment accepts&hellip;</span>
        }
      </div>

      <input
        #picker
        type="file"
        multiple
        [accept]="acceptAttribute()"
        (change)="onPicked($event)"
        hidden
      />
    </div>

    @if (formats(); as f) {
      <p class="dim note">{{ f.note }}</p>
    }

    @if (uploads().length > 0) {
      <div class="uploads">
        @for (upload of uploads(); track upload.id) {
          <div class="upload" [class]="upload.stage">
            <span class="file-icon"><app-icon name="document" [size]="15" /></span>

            <div class="detail">
              <div class="filename">
                {{ upload.file.name }}
                <span class="dim size">{{ kilobytes(upload.file.size) }}</span>
              </div>

              @switch (upload.stage) {
                @case ('queued') {
                  <div class="dim state">Waiting</div>
                }
                @case ('uploading') {
                  <div class="bar"><i [style.width.%]="upload.percent"></i></div>
                  <div class="dim state">Uploading &middot; {{ upload.percent }}%</div>
                }
                @case ('processing') {
                  <!-- Indeterminate on purpose: the server does not report parse and embedding
                       progress, and a bar that invents a number is worse than one that admits it
                       does not know. -->
                  <div class="bar indeterminate"><i></i></div>
                  <div class="dim state">Extracting text and indexing&hellip;</div>
                }
                @case ('done') {
                  <div class="state ok">
                    @if (upload.result?.alreadyIndexed) {
                      Already indexed &mdash; identical content, no new version created
                    } @else {
                      Indexed as version {{ upload.result?.version }} &middot;
                      {{ upload.result?.chunkCount }} chunk(s) &middot;
                      {{ upload.result?.extracted }}
                    }
                  </div>
                  @if (upload.result?.warning) {
                    <div class="notice warn" style="margin:6px 0 0">
                      {{ upload.result?.warning }}
                    </div>
                  }
                }
                @case ('failed') {
                  <div class="state bad">{{ upload.error }}</div>
                }
              }
            </div>

            <span class="status">
              @switch (upload.stage) {
                @case ('done') {
                  <app-icon name="check" [size]="15" />
                }
                @case ('failed') {
                  <app-icon name="close" [size]="15" />
                }
                @case ('queued') {
                  <app-icon name="pending" [size]="14" />
                }
                @default {
                  <span class="spin"></span>
                }
              }
            </span>
          </div>
        }
      </div>

      @if (!busy()) {
        <button class="secondary small" (click)="clear()">Clear list</button>
      }
    }
  `,
  styles: [
    `
      .dropzone {
        display: flex;
        align-items: center;
        gap: 16px;
        padding: 20px;
        background: var(--surface);
        border: 2px dashed var(--border);
        border-radius: 6px;
        cursor: pointer;
        transition:
          border-color 0.12s ease,
          background-color 0.12s ease;
      }

      .dropzone:hover,
      .dropzone:focus-visible {
        border-color: var(--b100);
        background: var(--n10);
      }

      /* A clearly different state while a file is over it. Without this, a drop that lands
         outside the zone looks identical to one that lands inside. */
      .dropzone.over {
        border-color: var(--b400);
        border-style: solid;
        background: var(--b50);
      }

      .dropzone-mark {
        display: grid;
        place-items: center;
        width: 44px;
        height: 44px;
        flex: none;
        border-radius: 8px;
        background: var(--b50);
        color: var(--b400);
      }

      .dropzone-text {
        display: flex;
        flex-direction: column;
        gap: 2px;
      }

      .dropzone-text span {
        font-size: 12.5px;
      }

      .note {
        margin: 8px 0 0;
        font-size: 12px;
      }

      .uploads {
        margin-top: 16px;
        border: 1px solid var(--border-subtle);
        border-radius: 6px;
        overflow: hidden;
      }

      .upload {
        display: grid;
        grid-template-columns: 28px 1fr 20px;
        gap: 12px;
        align-items: start;
        padding: 12px 14px;
        border-bottom: 1px solid var(--border-subtle);
        background: var(--surface);
      }

      .upload:last-child {
        border-bottom: none;
      }

      .upload.done {
        background: var(--g50);
      }

      .upload.failed {
        background: var(--r50);
      }

      .file-icon {
        display: grid;
        place-items: center;
        width: 28px;
        height: 28px;
        border-radius: 4px;
        background: var(--n20);
        color: var(--n300);
      }

      .filename {
        font-weight: 600;
        font-size: 13.5px;
        word-break: break-all;
      }

      .filename .size {
        margin-left: 6px;
        font-weight: 400;
        font-size: 12px;
      }

      .state {
        margin-top: 3px;
        font-size: 12px;
      }

      .state.ok {
        color: var(--g500);
      }

      .state.bad {
        color: var(--r500);
      }

      .bar {
        position: relative;
        height: 4px;
        margin-top: 8px;
        border-radius: 2px;
        background: var(--n30);
        overflow: hidden;
      }

      .bar i {
        display: block;
        height: 100%;
        border-radius: 2px;
        background: var(--b400);
        transition: width 0.15s ease;
      }

      .bar.indeterminate i {
        width: 40%;
        animation: slide 1.1s ease-in-out infinite;
      }

      @keyframes slide {
        0% {
          transform: translateX(-100%);
        }
        100% {
          transform: translateX(250%);
        }
      }

      .status {
        display: grid;
        place-items: center;
        padding-top: 4px;
      }

      .upload.done .status {
        color: var(--g400);
      }
      .upload.failed .status {
        color: var(--r400);
      }

      .spin {
        width: 12px;
        height: 12px;
        border: 2px solid var(--b75);
        border-top-color: var(--b400);
        border-radius: 50%;
        animation: spin 0.7s linear infinite;
      }

      @keyframes spin {
        to {
          transform: rotate(360deg);
        }
      }

      @media (prefers-reduced-motion: reduce) {
        .bar.indeterminate i {
          animation-duration: 3s;
        }
        .spin {
          animation-duration: 2s;
        }
      }
    `,
  ],
})
export class DocumentUpload {
  private readonly api = inject(WorkbenchApi);

  /** Raised when a file finishes indexing, so the page can refresh its document list. */
  readonly indexed = output<UploadResult>();

  protected readonly formats = signal<DocumentFormats | null>(null);
  protected readonly uploads = signal<Upload[]>([]);
  protected readonly dragging = signal(false);
  protected readonly busy = signal(false);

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

  protected megabytes(bytes: number): string {
    return (bytes / 1024 / 1024).toFixed(0);
  }

  protected kilobytes(bytes: number): string {
    return bytes < 1024 * 1024
      ? `${(bytes / 1024).toFixed(0)} KB`
      : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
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
      const problem = this.precheck(file);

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
  private precheck(file: File): string | null {
    const formats = this.formats();

    if (!formats) {
      return null;
    }

    if (file.size === 0) {
      return 'The file is empty.';
    }

    if (file.size > formats.maxUploadBytes) {
      return `The file is ${this.kilobytes(file.size)}. The limit is ${this.megabytes(
        formats.maxUploadBytes,
      )} MB.`;
    }

    const dot = file.name.lastIndexOf('.');
    const extension = dot >= 0 ? file.name.slice(dot).toLowerCase() : '';

    if (!formats.extensions.includes(extension)) {
      return `'${extension || 'no extension'}' is not supported. Accepted: ${formats.extensions.join(', ')}.`;
    }

    return null;
  }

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
