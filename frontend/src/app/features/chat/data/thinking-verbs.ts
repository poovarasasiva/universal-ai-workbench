/** Decoration for the wait. The real stage is always shown beside these. */
export const THINKING_VERBS: readonly string[] = [
  'Pondering',
  'Noodling',
  'Untangling',
  'Percolating',
  'Mulling',
  'Tinkering',
  'Connecting dots',
  'Brewing',
  'Sifting',
  'Puzzling it out',
];

/** What to say as a wait grows. Each entry applies from `after` seconds onwards. */
export const REASSURANCES: readonly { readonly after: number; readonly lines: readonly string[] }[] = [
  { after: 12, lines: ['The model runs on this computer’s CPU, so it takes a while.'] },
  {
    after: 45,
    lines: [
      'Reading the tool descriptions is usually the slowest part.',
      'The request is still open. You can keep this tab and do other things.',
    ],
  },
  {
    after: 120,
    lines: [
      'Answers here can take several minutes.',
      'Still waiting on the model. Press stop if you would rather not.',
      'The first question after a restart also loads the model.',
    ],
  },
];
