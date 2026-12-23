import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { Motion } from '../../core/motion';
import { Session } from '../../core/session';
import { IconComponent } from '../../shared/ui/icon';
import { RoleTag } from '../../shared/ui/role-tag';
import { PERMISSION_GROUPS } from './permission-catalog';

/** Who is signed in, which tenant, and a searchable view of what that lets them do. */
@Component({
  selector: 'app-profile-menu',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, RoleTag],
  host: {
    '(document:pointerdown)': 'onOutside($event)',
    '(document:keydown.escape)': 'open.set(false)',
  },
  templateUrl: './profile-menu.html',
  styleUrl: './profile-menu.css',
})
export class ProfileMenu {
  protected readonly session = inject(Session);
  protected readonly motion = inject(Motion);
  protected readonly open = signal(false);
  protected readonly query = signal('');
  protected readonly category = signal('all');

  protected readonly name = computed(() => this.session.current()?.userId ?? '');
  protected readonly initial = computed(() => this.name().charAt(0) || '?');
  protected readonly roles = computed(() => this.session.current()?.roles ?? []);
  protected readonly tenant = computed(() => this.session.current()?.tenantId ?? '');

  /** Only the entries this caller actually holds. */
  private readonly granted = computed(() =>
    PERMISSION_GROUPS.flatMap((group) =>
      Object.entries(group.permissions)
        .filter(([code]) => this.session.has(code))
        .map(([code, info]) => ({ code, ...info, group })),
    ),
  );

  protected readonly tabs = computed(() => [
    { id: 'all', label: 'All', count: this.granted().length },
    ...PERMISSION_GROUPS.map((group) => ({
      id: group.id,
      label: group.label,
      count: this.granted().filter((item) => item.group === group).length,
    })).filter((tab) => tab.count > 0),
  ]);

  protected readonly shown = computed(() => {
    const words = this.query().trim().toLowerCase();
    const category = this.category();

    return this.granted().filter(
      (item) =>
        (category === 'all' || item.group.id === category) &&
        (!words ||
          `${item.name} ${item.meaning} ${item.code} ${item.group.label}`.toLowerCase().includes(words)),
    );
  });

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected toggle(): void {
    this.query.set('');
    this.category.set('all');
    this.open.update((open) => !open);
  }

  protected onOutside(event: Event): void {
    if (!this.host.nativeElement.contains(event.target as Node)) {
      this.open.set(false);
    }
  }
}
