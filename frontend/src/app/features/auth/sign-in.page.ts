import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { Session } from '../../core/session';
import { BrandMarkComponent } from '../../layout/brand/brand-mark';
import { ThemeToggleComponent } from '../../layout/theme-switch/theme-switch';
import { IconComponent } from '../../shared/ui/icon';
import { RoleTag } from '../../shared/ui/role-tag';
import { Select, SelectOption } from '../../shared/ui/select/select';
import { SignInShowcase } from './components/showcase';
import { PERSONAS, Persona } from './data/personas';
import { ROLES } from './data/roles';

/**
 * Sign-in, laid out as an account picker: one click on a ready-made identity signs in, and
 * "Use another account" reveals the three fields for any other combination. The whole screen is
 * sized to fit a laptop without scrolling.
 */
@Component({
  selector: 'app-sign-in',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    BrandMarkComponent,
    ThemeToggleComponent,
    IconComponent,
    Select,
    RoleTag,
    SignInShowcase,
  ],
  templateUrl: './sign-in.page.html',
  styleUrl: './sign-in.page.css',
})
export class SignInPage {
  private readonly session = inject(Session);
  private readonly router = inject(Router);

  protected readonly personas = PERSONAS;
  protected readonly roleOptions: readonly SelectOption[] = ROLES.map((role) => ({
    value: role.value,
    label: role.value,
    description: role.summary,
    icon: role.icon,
  }));

  protected readonly custom = signal(false);
  protected readonly busy = signal(false);
  /** The persona being signed in, so only its row shows the spinner. */
  protected readonly pending = signal<Persona | null>(null);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    tenant: ['acme', [Validators.required, Validators.maxLength(64)]],
    user: ['alice', [Validators.required, Validators.maxLength(64)]],
    role: ['Admin', Validators.required],
  });

  protected async pick(persona: Persona): Promise<void> {
    this.pending.set(persona);
    await this.signIn(persona.tenant, persona.user, persona.role);
    this.pending.set(null);
  }

  protected async submit(): Promise<void> {
    if (this.form.invalid) {
      return;
    }

    const { tenant, user, role } = this.form.getRawValue();
    await this.signIn(tenant.trim(), user.trim(), role);
  }

  private async signIn(tenant: string, user: string, role: string): Promise<void> {
    if (this.busy()) {
      return;
    }

    this.busy.set(true);
    this.error.set(null);

    try {
      await this.session.signIn(tenant, user, [role]);

      // Resumes wherever the guard interrupted, falling back to chat for a direct visit.
      const next = new URLSearchParams(window.location.search).get('next');
      await this.router.navigateByUrl(next ?? '/chat');
    } catch {
      // Locally the overwhelmingly likely cause is that the API is not running.
      this.error.set('Could not reach the API. Is it running on http://localhost:5080?');
    } finally {
      this.busy.set(false);
    }
  }
}
