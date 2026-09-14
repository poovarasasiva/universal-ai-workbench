import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { Session } from '../../core/session';
import { BrandMarkComponent } from '../../layout/brand';
import { ThemeToggleComponent } from '../../layout/theme-toggle';
import { IconComponent } from '../../core/ui/icon';

/** The roles the development issuer will mint, with what each one is actually for. */
const ROLES = [
  { value: 'Viewer', summary: 'Read customers and orders' },
  { value: 'User', summary: 'Run workflows, read knowledge' },
  { value: 'Support', summary: 'Adds incidents and documents' },
  { value: 'Analyst', summary: 'May request a high-risk action' },
  { value: 'Admin', summary: 'May approve one, and administer capabilities' },
] as const;

/**
 * Sign-in.
 *
 * Its own route rather than a branch inside the shell. The shell was previously deciding between
 * "application" and "login form" in one template, which meant the layout component owned a form,
 * its validation and its error handling - and every change to either had to be made inside the
 * file that every other screen also depends on.
 *
 * The role picker is a list of cards rather than a select. A select shows one option at a time,
 * and the whole point of this screen during development is comparing what the roles can do: the
 * interesting act is signing in as Analyst, being refused, and signing in again as Admin.
 */
@Component({
  selector: 'app-sign-in',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, BrandMarkComponent, ThemeToggleComponent, IconComponent],
  template: `
    <div class="page">
      <div class="theme">
        <app-theme-toggle />
      </div>

      <div class="panel">
        <div class="head">
          <app-brand-mark [size]="44" />
          <div>
            <h1>AI Workbench</h1>
            <p class="tagline">Agentic AI Platform</p>
          </div>
        </div>

        <p class="lede">
          Tokens come from the local development issuer. It runs the same authentication pipeline an
          Entra ID deployment uses &mdash; only the issuer differs &mdash; and it is unavailable
          outside the Development environment.
        </p>

        <form [formGroup]="form" (ngSubmit)="submit()">
          <div class="field">
            <label for="tenant">Tenant</label>
            <input
              id="tenant"
              formControlName="tenant"
              autocomplete="off"
              spellcheck="false"
              placeholder="acme"
            />
            <p class="assist">The organisation whose data you will see.</p>
          </div>

          <div class="field">
            <label for="user">User</label>
            <input
              id="user"
              formControlName="user"
              autocomplete="off"
              spellcheck="false"
              placeholder="alice"
            />
            <p class="assist">Who the audit trail will record as the actor.</p>
          </div>

          <div class="field">
            <label id="role-label">Role</label>

            <div class="roles" role="radiogroup" aria-labelledby="role-label">
              @for (role of roles; track role.value) {
                <button
                  type="button"
                  role="radio"
                  class="role"
                  [class.picked]="form.controls.role.value === role.value"
                  [attr.aria-checked]="form.controls.role.value === role.value"
                  (click)="form.controls.role.setValue(role.value)"
                >
                  <span class="tick">
                    @if (form.controls.role.value === role.value) {
                      <app-icon name="check" [size]="12" />
                    }
                  </span>
                  <span class="role-text">
                    <span class="name">{{ role.value }}</span>
                    <span class="summary">{{ role.summary }}</span>
                  </span>
                </button>
              }
            </div>
          </div>

          @if (error(); as message) {
            <div class="notice error">
              <app-icon name="failed" [size]="14" />
              <span>{{ message }}</span>
            </div>
          }

          <button type="submit" class="submit" [disabled]="busy() || form.invalid">
            @if (busy()) {
              <app-icon name="running" [size]="14" class="spin" />
              Signing in&hellip;
            } @else {
              Sign in
            }
          </button>
        </form>
      </div>

      <p class="aside">
        Sign in as <strong>acme</strong>, then again as <strong>contoso</strong>, and run the same
        knowledge search. The second tenant sees none of the first one's documents.
      </p>
    </div>
  `,
  styles: [
    `
      /*
       * This component is its own scroll container, and that is not decoration.
       *
       * The application shell owns the viewport - html and body have overflow: hidden, so that the
       * chat screen has exactly one scrolling region instead of two. Sign-in renders outside that
       * shell, straight into the router outlet, so it inherited the locked body and nothing that
       * could scroll. On a short window, or at 125% zoom, or with the role list expanded, the
       * submit button was simply unreachable.
       *
       * Scrolling is restored here rather than by relaxing the global rule, because that rule is
       * what keeps chat from growing a second scrollbar. One page needs different behaviour, so
       * one page states it.
       */
      :host {
        display: block;
        height: 100vh;
        overflow-y: auto;
        overscroll-behavior: contain;
      }

      /*
       * A quiet gradient ground rather than a flat panel on flat grey. Two very low-contrast
       * radial washes in the brand blue: enough to give the page depth at a glance, far too
       * little to compete with the form.
       */
      .page {
        position: relative;
        display: grid;
        justify-items: center;

        /*
         * "safe" is the important word. Plain "center" on an overflowing grid pushes the first row
         * above the top of the scroll container, where it cannot be reached by scrolling - the
         * classic "centred layout that crops its own header". It falls back to start alignment
         * exactly when the content is too tall, which is precisely when centring stops helping.
         */
        align-content: safe center;

        gap: var(--s5);

        /* 100% of a host that is already viewport-height, so the panel is centred on a tall
           window and free to grow past it on a short one. */
        min-height: 100%;

        padding: var(--s8) var(--s4);
        background:
          radial-gradient(60rem 30rem at 15% -10%, var(--accent-subtle), transparent 60%),
          radial-gradient(50rem 28rem at 110% 110%, var(--accent-subtle), transparent 55%),
          var(--surface-sunken);

        /* The gradient must cover the scrolled area, not just the first viewport. */
        background-attachment: local;
      }

      .theme {
        position: absolute;
        top: var(--s4);
        right: var(--s4);
        z-index: 1;
      }

      .panel {
        width: 100%;
        max-width: 440px;
        padding: var(--s8);
        background: var(--surface-raised);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-lg);
        box-shadow: var(--shadow-overlay);
      }

      .head {
        display: flex;
        align-items: center;
        gap: var(--s3);
        margin-bottom: var(--s4);
      }

      .head h1 {
        margin: 0;
        font-size: 20px;
        letter-spacing: -0.01em;
      }

      .tagline {
        margin: 2px 0 0;
        color: var(--text-subtlest);
        font-size: 12px;
        font-weight: 500;
        letter-spacing: 0.02em;
      }

      .lede {
        margin: 0 0 var(--s5);
        color: var(--text-subtle);
        font-size: 13px;
        line-height: 1.5;
      }

      /*
       * One field per row.
       *
       * Two short inputs side by side saves a little height and costs more than it saves: the eye
       * has to decide whether they are one thing or two, and each gets half the width for no
       * reason. Tenant and user are separate decisions and read better stacked, with room for a
       * line saying what each one actually affects.
       */
      .assist {
        margin: var(--s1) 0 0;
        color: var(--text-subtlest);
        font-size: 11.5px;
      }

      /* ---- Role picker ---- */

      .roles {
        display: flex;
        flex-direction: column;
        gap: var(--s1);
      }

      button.role {
        display: flex;
        align-items: center;
        /* The global button rule centres its content, which is right for a button and wrong for
           a row of options - they have to align down a common left edge to be scannable. */
        justify-content: flex-start;
        gap: var(--s3);
        height: auto;
        width: 100%;
        padding: var(--s2) var(--s3);
        background: transparent;
        border: 1px solid var(--border);
        border-radius: var(--radius);
        color: var(--text);
        text-align: left;
        transition:
          background-color var(--fast) var(--ease),
          border-color var(--fast) var(--ease);
      }

      button.role:hover:not(:disabled) {
        background: var(--surface-hover);
        border-color: var(--border-strong);
      }

      button.role:active:not(:disabled) {
        transform: none;
      }

      button.role.picked {
        background: var(--surface-selected);
        border-color: var(--accent);
      }

      /* The tick well is always present, so selecting a role does not reflow the list by the
         width of an icon. */
      .tick {
        display: grid;
        place-items: center;
        flex: none;
        width: 18px;
        height: 18px;
        border: 1px solid var(--border-strong);
        border-radius: 50%;
        color: var(--on-accent);
        transition:
          background-color var(--fast) var(--ease),
          border-color var(--fast) var(--ease);
      }

      button.role.picked .tick {
        background: var(--accent);
        border-color: var(--accent);
      }

      .role-text {
        display: flex;
        flex-direction: column;
        gap: 1px;
        min-width: 0;
      }

      .role-text .name {
        font-size: 13px;
        font-weight: 600;
      }

      .role-text .summary {
        color: var(--text-subtle);
        font-size: 12px;
        font-weight: 400;
      }

      button.role.picked .role-text .summary {
        color: var(--text-selected);
      }

      /* ---- Submit ---- */

      button.submit {
        width: 100%;
        height: 38px;
        margin-top: var(--s5);
        font-size: 14px;
        font-weight: 600;
      }

      .notice.error {
        align-items: center;
        margin-top: var(--s4);
        margin-bottom: 0;
      }

      .aside {
        max-width: 440px;
        margin: 0;
        color: var(--text-subtlest);
        font-size: 12px;
        text-align: center;
        line-height: 1.5;
      }
    `,
  ],
})
export class SignInPage {
  private readonly session = inject(Session);
  private readonly router = inject(Router);

  protected readonly roles = ROLES;
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  /**
   * A typed non-nullable form. `nonNullable` is what makes the types honest: without it every
   * control is `string | null` forever, and the compiler makes every consumer handle a null that
   * a required text input cannot actually produce.
   */
  protected readonly form = inject(FormBuilder).nonNullable.group({
    tenant: ['acme', [Validators.required, Validators.maxLength(64)]],
    user: ['alice', [Validators.required, Validators.maxLength(64)]],
    role: ['Admin', Validators.required],
  });

  protected async submit(): Promise<void> {
    if (this.busy() || this.form.invalid) {
      return;
    }

    this.busy.set(true);
    this.error.set(null);

    const { tenant, user, role } = this.form.getRawValue();

    try {
      await this.session.signIn(tenant.trim(), user.trim(), [role]);

      // Resumes wherever the guard interrupted, falling back to chat for a direct visit.
      const next = new URLSearchParams(window.location.search).get('next');
      await this.router.navigateByUrl(next ?? '/chat');
    } catch {
      // Locally the overwhelmingly likely cause is that the API is not running, so say that
      // rather than surfacing a status code the reader would have to interpret.
      this.error.set('Could not reach the API. Is it running on http://localhost:5080?');
    } finally {
      this.busy.set(false);
    }
  }
}
