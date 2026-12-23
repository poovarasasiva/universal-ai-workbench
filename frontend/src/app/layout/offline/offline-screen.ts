import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Connectivity } from '../../core/connectivity';
import { IconComponent } from '../../shared/ui/icon';

/**
 * Covers the app while the server cannot be reached. It is drawn over the page rather than
 * replacing it, so nothing typed is lost and everything is where it was once the link returns.
 */
@Component({
  selector: 'app-offline-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    @if (connectivity.connection() !== 'online') {
      <div class="screen" role="alertdialog" aria-labelledby="offline-title" aria-describedby="offline-detail">
        <div class="link" aria-hidden="true">
          <span class="node">You</span>
          <span class="wire"><i></i><b>×</b></span>
          <span class="node">Server</span>
        </div>
        <h1 id="offline-title">{{ copy().title }}</h1>
        <p id="offline-detail">{{ copy().detail }}</p>
        <button type="button" (click)="connectivity.check()" [disabled]="connectivity.checking()">
          <app-icon name="refresh" [size]="14" [class.spin]="connectivity.checking()" />
          {{ connectivity.checking() ? 'Checking…' : 'Try now' }}
        </button>
        <small>Checking again every few seconds. This page returns by itself.</small>
      </div>
    }
  `,
  styles: `
    .screen { position: fixed; inset: 0; z-index: 1000; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: var(--s3); padding: var(--s5); background: radial-gradient(circle at 50% 35%, var(--accent-subtle), var(--surface-sunken) 60%); text-align: center; }
    h1 { margin: var(--s4) 0 0; }
    p { max-width: 46ch; margin: 0; color: var(--text-subtle); }
    small { color: var(--text-subtlest); }
    .link { display: flex; align-items: center; gap: var(--s3); }
    .node { display: grid; place-items: center; width: 76px; height: 76px; border: 1px solid var(--border-strong); border-radius: var(--radius-lg); background: var(--surface-raised); font-weight: 700; font-size: 12.5px; }
    .wire { position: relative; width: 150px; height: 2px; background: repeating-linear-gradient(90deg, var(--border-strong) 0 8px, transparent 8px 14px); }
    .wire i { position: absolute; top: -3px; left: 0; width: 8px; height: 8px; border-radius: 50%; background: var(--accent); box-shadow: 0 0 12px var(--accent); animation: probe 1.6s var(--ease) infinite; }
    .wire b { position: absolute; top: -13px; left: 50%; translate: -50%; padding: 0 4px; background: var(--surface-sunken); color: var(--danger-text); font-size: 20px; line-height: 26px; }
    @keyframes probe { from { left: 0; opacity: 1; } 80% { opacity: 1; } to { left: 45%; opacity: 0; } }
  `,
})
export class OfflineScreen {
  protected readonly connectivity = inject(Connectivity);

  protected readonly copy = computed(() =>
    this.connectivity.connection() === 'offline'
      ? { title: 'You are offline', detail: 'This device has no network connection. Check Wi-Fi or the cable.' }
      : { title: 'Cannot reach the server', detail: 'Your network is up, but the workbench server is not answering. It may be restarting.' },
  );
}
