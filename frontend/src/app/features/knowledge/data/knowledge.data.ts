import { IconName } from '../../../shared/ui/icon';

export interface Tip {
  readonly icon: IconName;
  readonly title: string;
  readonly detail: string;
}

export const TIPS: readonly Tip[] = [
  {
    icon: 'upload',
    title: 'Add your documents',
    detail: 'Policies, runbooks, FAQs. Upload a file or paste text.',
  },
  {
    icon: 'search',
    title: 'Ask in plain English',
    detail: 'Only your indexed documents are used to answer.',
  },
  {
    icon: 'verified',
    title: 'Check the sources',
    detail: 'Every citation shows the document and version.',
  },
];

export const EXAMPLE_QUESTIONS: readonly string[] = [
  'How long are client certificates valid for?',
  'How quickly must a critical incident be escalated?',
  'Why would API clients get 401 errors after a certificate rotation?',
];
