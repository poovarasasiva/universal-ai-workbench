import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * The AI Workbench mark: a bench with three pieces of work rising on it, and one spark.
 * Layered gradients and a top highlight give it depth; it is plain SVG, so it is sharp
 * at every size. public/favicon.svg draws the same shape.
 */
@Component({
  selector: 'app-brand-mark',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg
      [attr.width]="size()"
      [attr.height]="size()"
      viewBox="0 0 64 64"
      fill="none"
      role="img"
      aria-label="AI Workbench"
    >
      <defs>
        <linearGradient [attr.id]="id + '-bg'" x1="6" y1="2" x2="58" y2="62" gradientUnits="userSpaceOnUse">
          <stop stop-color="#59A6FF" />
          <stop offset="0.48" stop-color="#2A63F2" />
          <stop offset="1" stop-color="#132C8F" />
        </linearGradient>
        <radialGradient [attr.id]="id + '-shine'" cx="0.25" cy="0" r="0.9">
          <stop stop-color="#fff" stop-opacity="0.38" />
          <stop offset="1" stop-color="#fff" stop-opacity="0" />
        </radialGradient>
        <linearGradient [attr.id]="id + '-bar'" x1="0" y1="0" x2="0" y2="1">
          <stop stop-color="#fff" />
          <stop offset="1" stop-color="#CFE0FF" />
        </linearGradient>
      </defs>

      <rect width="64" height="64" rx="16" [attr.fill]="'url(#' + id + '-bg)'" />
      <rect width="64" height="64" rx="16" [attr.fill]="'url(#' + id + '-shine)'" />
      <rect x="0.75" y="0.75" width="62.5" height="62.5" rx="15.25" stroke="#fff" stroke-opacity="0.2" stroke-width="1.5" />

      <rect x="13" y="45" width="38" height="5" rx="2.5" [attr.fill]="'url(#' + id + '-bar)'" />
      <rect x="15.5" y="32" width="9" height="10" rx="3" fill="#fff" fill-opacity="0.55" />
      <rect x="27.5" y="24" width="9" height="18" rx="3" fill="#fff" fill-opacity="0.78" />
      <rect x="39.5" y="19" width="9" height="23" rx="3" [attr.fill]="'url(#' + id + '-bar)'" />

      <path d="M44 6.5c.7 3.8 2.2 5.3 6 6-3.8.7-5.3 2.2-6 6-.7-3.8-2.2-5.3-6-6 3.8-.7 5.3-2.2 6-6Z" fill="#8FF0FF" />
    </svg>
  `,
  styles: `
    :host {
      display: inline-flex;
      flex: none;
      line-height: 0;
    }
  `,
})
export class BrandMarkComponent {
  readonly size = input(28);

  /** Gradient ids are document-global, so each instance needs its own. */
  protected readonly id = `wb-${Math.random().toString(36).slice(2, 8)}`;
}
