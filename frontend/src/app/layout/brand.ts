import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * The AI Workbench mark.
 *
 * Drawn rather than borrowed. A product mark is the one glyph that must NOT come from an icon
 * set - a logo that is a stock icon in a rounded square is the most recognisable signature of a
 * prototype, because everyone has seen the same icon somewhere else.
 *
 * The form is a workbench read as geometry: a surface line with three elements standing on it,
 * rising left to right - both a bench with work on it and a progression. It holds up at 20px
 * because it is four shapes with generous spacing, and it survives dark mode because the
 * gradient is defined against the brand blue rather than against white.
 */
@Component({
  selector: 'app-brand-mark',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg
      [attr.width]="size()"
      [attr.height]="size()"
      viewBox="0 0 32 32"
      fill="none"
      xmlns="http://www.w3.org/2000/svg"
      role="img"
      aria-label="AI Workbench"
    >
      <rect width="32" height="32" [attr.rx]="size() > 24 ? 7 : 6" [attr.fill]="gradient" />

      <!-- The bench surface. -->
      <rect x="7" y="20.4" width="18" height="2.4" rx="1.2" fill="#fff" fill-opacity="0.95" />

      <!-- Three elements standing on it, rising. Different heights and opacities, so the mark
           reads as composed rather than as a bar chart. -->
      <rect x="7.8" y="15" width="4.2" height="4" rx="1.4" fill="#fff" fill-opacity="0.5" />
      <rect x="13.9" y="11.6" width="4.2" height="7.4" rx="1.4" fill="#fff" fill-opacity="0.72" />
      <rect x="20" y="7.8" width="4.2" height="11.2" rx="1.4" fill="#fff" />

      <!-- A single spark: the one element that is not structural. -->
      <circle cx="22.1" cy="4.6" r="1.5" fill="#fff" fill-opacity="0.55" />

      <defs>
        <linearGradient [attr.id]="id" x1="0" y1="0" x2="32" y2="32" gradientUnits="userSpaceOnUse">
          <stop stop-color="#2684FF" />
          <stop offset="1" stop-color="#0043A6" />
        </linearGradient>
      </defs>
    </svg>
  `,
  styles: [
    `
      :host {
        display: inline-flex;
        flex: none;
        line-height: 0;
      }
    `,
  ],
})
export class BrandMarkComponent {
  readonly size = input(28);

  /** Gradient ids are document-global: a second mark reusing one renders the first unpainted. */
  protected readonly id = `wb-${Math.random().toString(36).slice(2, 8)}`;
  protected readonly gradient = `url(#${this.id})`;
}
