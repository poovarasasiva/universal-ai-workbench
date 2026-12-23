import { Injectable, effect, signal } from '@angular/core';

const KEY = 'workbench.motion';

/**
 * Whether the interface animates. On by default: progress animation is how a long local-model
 * wait shows it is alive, and Windows' "animation effects" switch froze all of it. Anyone who
 * wants stillness turns it off in the profile menu; the choice is written to <html data-motion>.
 */
@Injectable({ providedIn: 'root' })
export class Motion {
  private readonly state = signal(read());
  readonly reduced = this.state.asReadonly();

  constructor() {
    effect(() => {
      document.documentElement.dataset['motion'] = this.state() ? 'reduced' : 'full';
    });
  }

  toggle(): void {
    this.state.update((value) => !value);

    try {
      localStorage.setItem(KEY, this.state() ? 'reduced' : 'full');
    } catch {
      // Storage disabled: the choice still holds for this page.
    }
  }
}

/** For code that animates from script. */
export function motionReduced(): boolean {
  return document.documentElement.dataset['motion'] === 'reduced';
}

function read(): boolean {
  try {
    return localStorage.getItem(KEY) === 'reduced';
  } catch {
    return false;
  }
}
