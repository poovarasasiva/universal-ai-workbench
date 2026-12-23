/**
 * Finds where in a retrieved passage the question and answer are supported. This is plain word
 * overlap, computed here: it points the reader at the likely sentence, it is not the model's claim.
 */
export interface Segment {
  readonly text: string;
  readonly hit: boolean;
}

export interface Match {
  /** The best-matching sentence, split into plain and matched words. */
  readonly snippet: readonly Segment[];
  /** The whole passage, with the best sentence marked. */
  readonly passage: readonly Segment[];
  /** 1-based position of the best sentence, or 0 when no words matched. */
  readonly sentence: number;
  readonly sentences: number;
}

const STOP = new Set(
  (
    'the and for are was were with that this from have has had not but you your our their its ' +
    'how what when where which who why can will would should could must may does did into per ' +
    'any all been being them they then than there here about after before also only'
  ).split(' '),
);

const WORD = /[\p{L}\p{N}]+/gu;

/** A crude stem, so "certificate" matches "certificates". */
const stem = (word: string) => word.toLowerCase().replace(/(?<=.{3})(ies|es|s)$/, '');

const keywords = (text: string) =>
  new Set(
    (text.match(WORD) ?? [])
      .filter((word) => (word.length > 2 || /\d/.test(word)) && !STOP.has(word.toLowerCase()))
      .map(stem),
  );

export function matchPassage(excerpt: string, context: string): Match {
  const wanted = keywords(context);
  const sentences = excerpt.split(/(?<=[.!?])\s+|\n+/).filter((part) => part.trim());

  let best = 0;
  let score = 0;

  sentences.forEach((sentence, index) => {
    const found = [...keywords(sentence)].filter((word) => wanted.has(word)).length;

    if (found > score) {
      score = found;
      best = index;
    }
  });

  const top = sentences[best] ?? excerpt;

  return {
    snippet: markWords(top, wanted),
    passage: sentences.map((text, index) => ({ text, hit: score > 0 && index === best })),
    sentence: score > 0 ? best + 1 : 0,
    sentences: sentences.length,
  };
}

function markWords(text: string, wanted: ReadonlySet<string>): Segment[] {
  const segments: Segment[] = [];
  let last = 0;

  for (const found of text.matchAll(WORD)) {
    if (wanted.has(stem(found[0]))) {
      segments.push({ text: text.slice(last, found.index), hit: false });
      segments.push({ text: found[0], hit: true });
      last = found.index + found[0].length;
    }
  }

  segments.push({ text: text.slice(last), hit: false });

  return segments.filter((segment) => segment.text);
}

/** Splits an answer around its "[n]" markers so each can be rendered as a button. */
export function splitReferences(
  answer: string,
  known: ReadonlySet<number>,
): { readonly text: string; readonly ref: number | null }[] {
  return answer.split(/(\[\d+\])/).map((text) => {
    const number = Number(/^\[(\d+)\]$/.exec(text)?.[1]);

    return { text, ref: known.has(number) ? number : null };
  });
}
