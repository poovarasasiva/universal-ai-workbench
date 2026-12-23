import { ChangeDetectionStrategy, Component, computed, inject, output } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { WorkbenchApi } from '../../../core/workbench.api';
import { IconComponent } from '../../../shared/ui/icon';
import { BrandMarkComponent } from '../../../layout/brand/brand-mark';
import { SUGGESTIONS } from '../data/suggestions';

/** The empty thread: what this is for, four ways to start, and what to expect. */
@Component({
  selector: 'app-chat-welcome',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, BrandMarkComponent],
  template: `
    <app-brand-mark [size]="44" class="rise" />
    <h2 class="rise" style="--i: 1">What can I find for you?</h2>
    <p class="rise" style="--i: 2">
      Ask about an order, a customer or an incident. Answers are looked up, not recalled from memory.
    </p>

    <div class="cards">
      @for (item of suggestions; track item.prompt) {
        <button type="button" class="plain suggestion rise" [style.--i]="$index + 3" (click)="picked.emit(item.prompt)">
          <span class="glyph"><app-icon [name]="item.icon" [size]="16" /></span>
          <span class="copy">
            <span class="title">{{ item.title }}</span>
            <span class="prompt">{{ item.prompt }}</span>
          </span>
        </button>
      }
    </div>

    <ul class="facts rise" style="--i: 7">
      @if (toolCount(); as count) {
        <li><app-icon name="capability" [size]="13" /> {{ count }} tools available to you</li>
      }
      <li><app-icon name="layers" [size]="13" /> Every answer shows its steps</li>
      <li><app-icon name="verified" [size]="13" /> High-risk actions wait for approval</li>
    </ul>
  `,
  styleUrl: './chat-welcome.css',
})
export class ChatWelcome {
  private readonly api = inject(WorkbenchApi);

  readonly picked = output<string>();
  protected readonly suggestions = SUGGESTIONS;

  private readonly capabilities = rxResource({ stream: () => this.api.capabilities() });
  protected readonly toolCount = computed(() =>
    this.capabilities.hasValue() ? this.capabilities.value()!.length : 0,
  );
}
