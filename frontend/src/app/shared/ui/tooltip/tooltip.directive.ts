import { DestroyRef, Directive, ElementRef, inject, input } from '@angular/core';

/**
 * A tooltip drawn on <body>, so no scrolling or clipping container can cut it off.
 * Empty text disables it, which is how the expanded sidebar switches tooltips off.
 */
@Directive({
  selector: '[appTooltip]',
  host: {
    '(mouseenter)': 'show()',
    '(focus)': 'show()',
    '(mouseleave)': 'hide()',
    '(blur)': 'hide()',
    '(click)': 'hide()',
  },
})
export class TooltipDirective {
  readonly appTooltip = input<string>('');
  readonly tooltipSide = input<'right' | 'bottom' | 'top'>('top');

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private bubble?: HTMLElement;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.hide());
  }

  protected show(): void {
    const text = this.appTooltip();

    if (!text || this.bubble) {
      return;
    }

    const bubble = document.createElement('div');
    bubble.className = `app-tooltip ${this.tooltipSide()}`;
    bubble.setAttribute('role', 'tooltip');
    bubble.textContent = text;
    document.body.appendChild(bubble);

    const anchor = this.host.nativeElement.getBoundingClientRect();
    const size = bubble.getBoundingClientRect();
    const gap = 10;
    let top = anchor.top - size.height - gap;
    let left = anchor.left + (anchor.width - size.width) / 2;

    if (this.tooltipSide() === 'right') {
      top = anchor.top + (anchor.height - size.height) / 2;
      left = anchor.right + gap;
    } else if (this.tooltipSide() === 'bottom') {
      top = anchor.bottom + gap;
    }

    bubble.style.top = `${Math.max(6, top)}px`;
    bubble.style.left = `${Math.max(6, Math.min(left, window.innerWidth - size.width - 6))}px`;
    this.bubble = bubble;
  }

  protected hide(): void {
    this.bubble?.remove();
    this.bubble = undefined;
  }
}
