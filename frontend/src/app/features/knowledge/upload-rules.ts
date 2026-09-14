import { DocumentFormats } from '../../core/api.types';

/**
 * What can be uploaded, and how sizes are phrased.
 *
 * Pure functions, separated from the component for one concrete reason: inside it they could only
 * be tested by constructing a component, a DOM and a fake API. They decide whether a file is
 * accepted and what a reader is told when it is not — which is exactly the kind of logic that
 * should be cheap to test at every boundary.
 *
 * The rules mirror the server's, and mirroring is all they do. The API re-checks size, extension
 * and extracted length; rejecting here only saves the user an upload that was going to fail.
 */

/** Bytes as whole megabytes, for stating a limit. */
export function megabytes(bytes: number): string {
  return (bytes / (1024 * 1024)).toFixed(0);
}

/**
 * A file size as a person would write it.
 *
 * Kilobytes below a megabyte and megabytes above, because "0.02 MB" and "1536 KB" are both things
 * a reader has to convert in their head.
 */
export function fileSize(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }

  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(0)} KB`;
  }

  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/** The extension of a filename, lowercased and including the dot. Empty when there is none. */
export function extensionOf(name: string): string {
  const dot = name.lastIndexOf('.');

  return dot >= 0 ? name.slice(dot).toLowerCase() : '';
}

/**
 * Why this file cannot be uploaded, or null if it can.
 *
 * Returns the sentence shown to the user rather than a code, because each reason needs different
 * wording and there is exactly one place that displays it. A code would be indirection with one
 * consumer.
 *
 * Unknown formats mean the server has not said what it accepts yet; the file is allowed through
 * and the server decides. Guessing a rule while waiting for the real one would reject files that
 * are perfectly valid.
 */
export function rejectionReason(file: File, formats: DocumentFormats | null): string | null {
  if (!formats) {
    return null;
  }

  if (file.size === 0) {
    // Usually a folder dragged in, or a file still being written by another program.
    return 'The file is empty.';
  }

  if (file.size > formats.maxUploadBytes) {
    return `The file is ${fileSize(file.size)}. The limit is ${megabytes(formats.maxUploadBytes)} MB.`;
  }

  const extension = extensionOf(file.name);

  if (!formats.extensions.includes(extension)) {
    return `'${extension || 'no extension'}' is not supported. Accepted: ${formats.extensions.join(', ')}.`;
  }

  return null;
}
