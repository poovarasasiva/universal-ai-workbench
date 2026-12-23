import { IconName } from '../ui/icon';

export type Tone = 'accent' | 'success' | 'warning' | 'danger';

/** A small labelled thing on the demo screen: a button, chip, card or list row. */
export interface Item {
  readonly text: string;
  readonly sub?: string;
  readonly icon?: IconName;
  readonly tone?: Tone;
  /** When the demo cursor clicks it, in milliseconds from the start of the step. */
  readonly tap?: number;
}

/**
 * One piece of the miniature screen. Blocks stack top to bottom; `at` is when a block appears,
 * in milliseconds, and no `at` means it is there from the start.
 */
export type Block = { readonly at?: number } & (
  | { readonly kind: 'input'; readonly text: string; readonly send?: Item }
  | { readonly kind: 'row'; readonly items: readonly Item[] }
  | { readonly kind: 'card'; readonly item: Item }
  | { readonly kind: 'bubble'; readonly text: string; readonly mine?: boolean }
  | { readonly kind: 'checks'; readonly items: readonly string[] }
  | { readonly kind: 'columns'; readonly columns: readonly Column[] }
  | { readonly kind: 'meter'; readonly text: string; readonly percent: number }
  | { readonly kind: 'bars'; readonly values: readonly number[] }
  | { readonly kind: 'panel'; readonly title: string; readonly items: readonly Item[] }
);

export interface Column {
  readonly title: string;
  readonly tone?: Tone;
  readonly items: readonly Item[];
}

export interface GuideStep {
  readonly title: string;
  readonly caption: string;
  readonly blocks: readonly Block[];
}

export interface Guide {
  readonly title: string;
  /** The screen the demo imitates; also highlights it in the miniature sidebar. */
  readonly screen: IconName;
  /** What problem this screen solves, in one plain sentence. */
  readonly solves: string;
  readonly canDo: readonly string[];
  readonly steps: readonly GuideStep[];
}
