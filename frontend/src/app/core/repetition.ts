const COPIES = 4;
const MIN_BLOCK = 20;
const MAX_BLOCK = 400;
/** Three words in a row, so rules, dividers and runs of digits never count. */
const PROSE = /\p{L}+\s+\p{L}+\s+\p{L}+/u;

/**
 * Small local models sometimes get stuck and write the same sentence until they hit the output
 * limit. When the text ends in four identical copies of a block of prose, this returns the text
 * with a single copy left; otherwise null.
 */
export function trimRepetition(text: string): string | null {
  const longest = Math.min(MAX_BLOCK, Math.floor(text.length / COPIES));

  for (let size = MIN_BLOCK; size <= longest; size++) {
    let start = text.length - 1;

    // Walk back while every character equals the one a block later.
    while (start >= size && text[start - size] === text[start]) {
      start--;
    }

    const repeated = text.length - 1 - start + size;

    if (repeated >= size * COPIES && PROSE.test(text.slice(-size))) {
      return endAtSentence(text, text.length - repeated + size, size);
    }
  }

  return null;
}

/** The repeats rarely line up with a sentence, so the kept copy runs on to its full stop. */
function endAtSentence(text: string, cut: number, reach: number): string {
  const from = cut - 2;
  const stop = text.slice(from, from + reach).search(/[.!?\n]/);

  return text.slice(0, stop < 0 ? cut : from + stop + 1).trimEnd();
}
