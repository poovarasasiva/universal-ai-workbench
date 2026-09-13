import { Component, OnInit, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import { Capability } from '../core/api.types';
import { Session } from '../core/session';

/**
 * What this caller may actually do.
 *
 * The list comes from the server filtered by permission, so it matches what the authorization
 * pipeline would allow rather than describing the full registry. Signing in with a weaker role
 * shortens it, which is the quickest way to see the permission model behave.
 */
@Component({
  selector: 'app-capabilities',
  template: `
    <h1>Capabilities</h1>
    <p class="subtitle">
      Everything the assistant can do on your behalf. The list is filtered by your permissions, so
      it shows what you could actually invoke &mdash; sign in with a weaker role and it gets
      shorter.
    </p>

    <div class="card">
      <div class="card-head">
        <strong>{{ session.current()?.roles?.join(', ') }}</strong>
        <span class="dim" style="font-size:0.82rem">
          {{ capabilities().length }} available &middot; {{ session.permissions().length }} permissions
        </span>
      </div>

      @if (capabilities().length === 0) {
        <div class="empty">{{ busy() ? 'Loading...' : 'No capabilities available to this role.' }}</div>
      } @else {
        <table>
          <thead>
            <tr>
              <th>Capability</th>
              <th>Risk</th>
              <th>Approval</th>
            </tr>
          </thead>
          <tbody>
            @for (capability of capabilities(); track capability.name) {
              <tr>
                <td>
                  <div class="mono">{{ capability.name }}</div>
                  <div class="dim" style="font-size:0.82rem">{{ capability.description }}</div>
                </td>
                <td style="white-space:nowrap">
                  <span class="badge"
                        [class.ok]="capability.risk === 'Read'"
                        [class.warn]="capability.risk === 'HighRiskWrite'"
                        [class.danger]="capability.risk === 'Critical'">
                    {{ capability.risk }}
                  </span>
                </td>
                <td class="dim" style="font-size:0.85rem">
                  {{ capability.requiresApproval ? 'Human approval required' : '&mdash;' }}
                </td>
              </tr>
            }
          </tbody>
        </table>
      }
    </div>

    <h2>How a call is authorised</h2>
    <div class="card">
      <p class="dim" style="margin-top:0;font-size:0.9rem">
        The model decides <em>what</em> capability it wants. The application decides
        <em>whether</em> it is allowed. Deterministic code decides <em>how</em> it happens.
      </p>
      <ol class="dim" style="font-size:0.9rem;margin:0;padding-left:1.2rem">
        <li>Is the capability enabled in this deployment?</li>
        <li>Is it in the running workflow's declared allow-list?</li>
        <li>Does the caller hold the required permission?</li>
        <li>Beyond a low-risk write, do they also hold <span class="mono">highrisk.execute</span>?</li>
        <li>Does the risk level require a human approval first?</li>
      </ol>
      <p class="dim" style="font-size:0.9rem;margin-bottom:0">
        None of these consult the model, so persuading it changes none of them.
      </p>
    </div>
  `,
})
export class CapabilitiesPage implements OnInit {
  private readonly api = inject(WorkbenchApi);
  protected readonly session = inject(Session);

  protected readonly capabilities = signal<Capability[]>([]);
  protected readonly busy = signal(true);

  async ngOnInit(): Promise<void> {
    try {
      this.capabilities.set(await firstValueFrom(this.api.capabilities()));
    } catch {
      this.capabilities.set([]);
    } finally {
      this.busy.set(false);
    }
  }
}
