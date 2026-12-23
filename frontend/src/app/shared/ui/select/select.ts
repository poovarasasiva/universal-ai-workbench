import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  model,
  signal,
} from '@angular/core';
import { IconComponent, IconName } from '../icon';

export interface SelectOption {
  readonly value: string;
  readonly label: string;
  readonly description?: string;
  readonly icon?: IconName;
  readonly disabled?: boolean;
}

/**
 * A dropdown that can show a description per option, which a native <select> cannot.
 * Usage: <app-select [options]="options" [(value)]="choice" label="Workflow" />
 */
@Component({
  selector: 'app-select',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  host: {
    '(document:pointerdown)': 'onOutside($event)',
    '(keydown)': 'onKey($event)',
  },
  templateUrl: './select.html',
  styleUrl: './select.css',
})
export class Select {
  readonly options = input.required<readonly SelectOption[]>();
  readonly value = model<string>('');
  readonly label = input<string>('Choose');
  readonly placeholder = input('Choose…');

  protected readonly open = signal(false);
  protected readonly cursor = signal(0);
  protected readonly selected = computed(() =>
    this.options().find((option) => option.value === this.value()),
  );

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected toggle(): void {
    this.cursor.set(Math.max(0, this.options().findIndex((o) => o.value === this.value())));
    this.open.update((open) => !open);
  }

  protected pick(option: SelectOption): void {
    if (option.disabled) {
      return;
    }

    this.value.set(option.value);
    this.open.set(false);
  }

  protected onOutside(event: Event): void {
    if (!this.host.nativeElement.contains(event.target as Node)) {
      this.open.set(false);
    }
  }

  protected onKey(event: KeyboardEvent): void {
    if (!this.open()) {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        this.toggle();
      }
      return;
    }

    const count = this.options().length;

    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const step = event.key === 'ArrowDown' ? 1 : -1;
      this.cursor.update((index) => (index + step + count) % count);
    } else if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      this.pick(this.options()[this.cursor()]);
    } else if (event.key === 'Escape') {
      this.open.set(false);
    }
  }
}
