/**
 * How long something took, as a person would say it.
 *
 * Shared because two screens formatted durations with the same expression written twice, and they
 * had already begun to diverge in how they chose the start time. Duplicated formatting is the kind
 * of thing that stays consistent right up until somebody improves one copy.
 */
export function formatDuration(seconds: number): string {
  const whole = Math.max(0, Math.round(seconds));

  if (whole < 60) {
    return `${whole}s`;
  }

  const minutes = Math.floor(whole / 60);

  if (minutes < 60) {
    return `${minutes}m ${whole % 60}s`;
  }

  // Hours matter for workflow runs, which can legitimately take that long when one is waiting on
  // a person. "312m" is a number nobody converts in their head.
  return `${Math.floor(minutes / 60)}h ${minutes % 60}m`;
}

/**
 * How long a run took, or has been going.
 *
 * Returns null when there is no honest answer. That is the case for a run closed by reconciliation:
 * its completedAt records when the abandonment was noticed, not when the work stopped, so
 * subtracting produces a number that describes nothing. A caller showing "—" is telling the truth;
 * a caller showing "317m 58s" is not.
 */
export function elapsedBetween(
  startedAt: string | null | undefined,
  completedAt: string | null | undefined,
  abandoned = false,
): string | null {
  if (abandoned || !startedAt) {
    return null;
  }

  const start = new Date(startedAt).getTime();
  const end = completedAt ? new Date(completedAt).getTime() : Date.now();

  if (Number.isNaN(start) || Number.isNaN(end)) {
    return null;
  }

  return formatDuration((end - start) / 1000);
}
