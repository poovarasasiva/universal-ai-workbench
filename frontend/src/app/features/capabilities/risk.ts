import { BadgeTone } from '../../shared/ui/badge';
import { IconName } from '../../shared/ui/icon';

/** How one risk level should be presented, everywhere it appears. */
export interface RiskLook {
  readonly label: string;
  readonly tone: BadgeTone;
  readonly icon: IconName;
  /** Severity 0-3, used for the bar. A number the eye can compare without reading. */
  readonly severity: number;
  readonly meaning: string;
}

/**
 * Risk, as something you can see rather than something you have to parse.
 *
 * "HighRiskWrite" in a table cell is a type name that leaked into an interface: it is camel case,
 * it is not a phrase anyone says, and - most importantly - it gives the eye nothing to compare.
 * Four rows of similar-length words all read the same at a glance, which is exactly wrong for the
 * one column where the difference matters most.
 *
 * So each level gets a phrase, a tone, and a severity the bar renders. Colour is never the only
 * signal: the bar length and the icon both carry it too, because a colour-blind administrator
 * deciding what the platform may do is not an edge case to shrug at.
 */
const LOOKS: Record<string, RiskLook> = {
  Read: {
    label: 'Read only',
    tone: 'success',
    icon: 'succeeded',
    severity: 0,
    meaning: 'Reads data. Changes nothing.',
  },
  LowRiskWrite: {
    label: 'Low-risk write',
    tone: 'info',
    icon: 'info',
    severity: 1,
    meaning: 'Writes data, but nothing costly to undo.',
  },
  HighRiskWrite: {
    label: 'High risk',
    tone: 'warning',
    icon: 'warning',
    severity: 2,
    meaning: 'Changes data in a way that is hard to reverse. Needs approval before it runs.',
  },
  Critical: {
    label: 'Critical',
    tone: 'danger',
    icon: 'risk',
    severity: 3,
    meaning: 'Consequential and effectively irreversible. Needs approval before it runs.',
  },
};

const UNKNOWN: RiskLook = {
  label: 'Unknown',
  tone: 'neutral',
  icon: 'help',
  severity: 0,
  meaning: 'This deployment reported a risk level this interface does not recognise.',
};

export function riskLook(risk: string): RiskLook {
  return LOOKS[risk] ?? UNKNOWN;
}
