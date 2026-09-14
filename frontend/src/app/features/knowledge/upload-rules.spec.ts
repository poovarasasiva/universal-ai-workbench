import { describe, expect, it } from 'vitest';
import { DocumentFormats } from '../../core/api.types';
import { extensionOf, fileSize, megabytes, rejectionReason } from './upload-rules';

/**
 * Upload rules.
 *
 * These are tested at all because they were extracted from the component. Inside it, exercising
 * "what happens to a file with no extension" meant building a component, a DOM and a fake API —
 * so it was never exercised, which is the usual fate of logic that lives somewhere awkward.
 */
describe('upload rules', () => {
  const formats: DocumentFormats = {
    extensions: ['.pdf', '.docx', '.md', '.txt'],
    maxUploadBytes: 10 * 1024 * 1024,
    maxExtractedCharacters: 500_000,
    note: '',
  };

  /**
   * A File of a stated size without allocating it.
   *
   * File.size is read-only and derived from the content, so a 12 MB case would otherwise mean
   * allocating 12 MB per test. Defining the property directly keeps the suite fast and says
   * plainly that only the size matters here.
   */
  const file = (name: string, size: number): File =>
    Object.defineProperty(new File([], name), 'size', { value: size });

  describe('rejectionReason', () => {
    it('accepts a supported file within the limit', () => {
      expect(rejectionReason(file('policy.pdf', 1024), formats)).toBeNull();
    });

    it('rejects an empty file, which is usually a folder or a partial write', () => {
      expect(rejectionReason(file('empty.pdf', 0), formats)).toBe('The file is empty.');
    });

    it('rejects a file over the limit, and says both numbers', () => {
      // A limit message that does not say how far over you are makes the reader guess.
      const reason = rejectionReason(file('huge.pdf', 12 * 1024 * 1024), formats);

      expect(reason).toContain('12.0 MB');
      expect(reason).toContain('10 MB');
    });

    it('rejects an unsupported extension, and lists what is accepted', () => {
      const reason = rejectionReason(file('sheet.xlsx', 1024), formats);

      expect(reason).toContain('.xlsx');
      expect(reason).toContain('.pdf');
    });

    it('names the problem when there is no extension at all', () => {
      // "'' is not supported" would be baffling.
      expect(rejectionReason(file('README', 1024), formats)).toContain('no extension');
    });

    it('accepts an extension whatever its case', () => {
      expect(rejectionReason(file('POLICY.PDF', 1024), formats)).toBeNull();
    });

    it('allows anything through before the server has said what it accepts', () => {
      // Guessing a rule while waiting for the real one would reject perfectly valid files.
      expect(rejectionReason(file('anything.xyz', 1024), null)).toBeNull();
    });

    it('checks size before extension, so the more specific problem is reported', () => {
      // A 12 MB .xlsx has two problems. The size is the one the user can act on by choosing a
      // different file; the extension tells them to give up.
      const reason = rejectionReason(file('huge.xlsx', 12 * 1024 * 1024), formats);

      expect(reason).toContain('MB');
    });
  });

  describe('fileSize', () => {
    it.each([
      [512, '512 B'],
      [2048, '2 KB'],
      [5 * 1024 * 1024, '5.0 MB'],
    ])('renders %i bytes as %s', (bytes, expected) => {
      expect(fileSize(bytes)).toBe(expected);
    });

    it('does not report a small file in megabytes', () => {
      // "0.02 MB" is a number nobody converts in their head.
      expect(fileSize(20 * 1024)).not.toContain('MB');
    });
  });

  describe('extensionOf', () => {
    it.each([
      ['policy.pdf', '.pdf'],
      ['Policy.PDF', '.pdf'],
      ['archive.tar.gz', '.gz'],
      ['README', ''],
      ['.gitignore', '.gitignore'],
    ])('reads %s as "%s"', (name, expected) => {
      expect(extensionOf(name)).toBe(expected);
    });
  });

  describe('megabytes', () => {
    it('states a limit as a whole number', () => {
      expect(megabytes(10 * 1024 * 1024)).toBe('10');
    });
  });
});
