import { describe, expect, it } from 'vitest';
import { trimRepetition } from './repetition';

const sentence = 'The order has been delivered by DHL. ';

describe('trimRepetition', () => {
  it('keeps one copy of a sentence stuck on repeat', () => {
    const text = `Order ORD-1001 was shipped. ${sentence.repeat(6)}The order has`;

    expect(trimRepetition(text)).toBe(`Order ORD-1001 was shipped. ${sentence.trim()}`);
  });

  it('leaves a sentence said three times alone', () => {
    expect(trimRepetition(sentence.repeat(3))).toBeNull();
  });

  it('ignores dividers and similar but different lines', () => {
    expect(trimRepetition('-'.repeat(200))).toBeNull();
    expect(
      trimRepetition([1, 2, 3, 4, 5].map((n) => `- item ${n} is in stock today\n`).join('')),
    ).toBeNull();
  });
});
