import { Injectable, signal } from '@angular/core';

const KEY = 'workbench.sidebar';

/** Whether the sidebar is expanded. Collapsed unless the user has chosen otherwise. */
@Injectable({ providedIn: 'root' })
export class SidebarState {
  private readonly state = signal(read());
  readonly expanded = this.state.asReadonly();

  toggle(): void {
    this.state.update((value) => !value);

    try {
      localStorage.setItem(KEY, this.state() ? 'expanded' : 'collapsed');
    } catch {
      // Storage disabled: the choice still holds for this page.
    }
  }
}

function read(): boolean {
  try {
    return localStorage.getItem(KEY) === 'expanded';
  } catch {
    return false;
  }
}
