import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { IconComponent, IconName } from './icon';

/**
 * The icon component.
 *
 * Two properties are worth pinning. First, that icons are built as real SVG elements rather than
 * parsed from an HTML string - the old implementation needed a sanitizer bypass, and a component
 * that takes a string and trusts it is exactly what later gets handed a value from an API "just
 * this once". Second, the accessibility default: icons sit beside their own labels, so announcing
 * the picture as well would make a screen reader say everything twice.
 */
describe('IconComponent', () => {
  @Component({
    imports: [IconComponent],
    template: `<app-icon [name]="name()" [size]="size()" [label]="label()" />`,
  })
  class Host {
    readonly name = signal<IconName>('chat');
    readonly size = signal(16);
    readonly label = signal<string | null>(null);
  }

  let fixture: ReturnType<typeof TestBed.createComponent<Host>>;

  beforeEach(() => {
    fixture = TestBed.createComponent(Host);
  });

  const svg = () => {
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).querySelector('svg');
  };

  it('renders an svg', () => {
    expect(svg()).toBeTruthy();
  });

  it('builds real SVG elements rather than parsing markup', () => {
    // Namespace is the tell: an element created by innerHTML inside a non-SVG context would not
    // carry the SVG namespace, and would not render.
    const element = svg();

    expect(element?.namespaceURI).toBe('http://www.w3.org/2000/svg');
    expect(element?.childElementCount).toBeGreaterThan(0);

    for (const child of Array.from(element?.children ?? [])) {
      expect(child.namespaceURI).toBe('http://www.w3.org/2000/svg');
    }
  });

  it('draws in the surrounding text colour', () => {
    // What makes an icon follow its context - the nav's active state changes one CSS property and
    // the icon comes with it.
    expect(svg()?.getAttribute('stroke')).toBe('currentColor');
  });

  it('is hidden from screen readers when it has no label', () => {
    const element = svg();

    expect(element?.getAttribute('aria-hidden')).toBe('true');
    expect(element?.hasAttribute('aria-label')).toBe(false);
  });

  it('is announced when it is the only label', () => {
    fixture.componentInstance.label.set('Refresh');

    const element = svg();

    expect(element?.getAttribute('role')).toBe('img');
    expect(element?.getAttribute('aria-label')).toBe('Refresh');
    expect(element?.hasAttribute('aria-hidden')).toBe(false);
  });

  it('swaps the drawing when the name changes', () => {
    const first = svg()?.innerHTML;

    fixture.componentInstance.name.set('workflows');

    expect(svg()?.innerHTML).not.toBe(first);
  });

  it('thins the stroke at small sizes so the set still looks uniform', () => {
    fixture.componentInstance.size.set(12);
    expect(svg()?.getAttribute('stroke-width')).toBe('1.75');

    fixture.componentInstance.size.set(16);
    expect(svg()?.getAttribute('stroke-width')).toBe('2');
  });

  it('renders every icon in the vocabulary', () => {
    // Guards against an import being dropped during a refactor: a missing Lucide export would
    // render an empty square, which is easy to miss on a screen nobody opened that day.
    const names: IconName[] = [
      'chat',
      'knowledge',
      'workflows',
      'approvals',
      'capabilities',
      'user',
      'logout',
      'brand',
      'light',
      'dark',
      'system',
      'send',
      'upload',
      'search',
      'refresh',
      'filter',
      'add',
      'remove',
      'close',
      'back',
      'run',
      'pending',
      'running',
      'succeeded',
      'failed',
      'denied',
      'approved',
      'check',
      'warning',
      'info',
      'help',
      'document',
      'model',
      'retrieval',
      'capability',
      'guardrail',
      'risk',
      'agent',
      'activity',
      'chevronRight',
      'chevronDown',
    ];

    for (const name of names) {
      fixture.componentInstance.name.set(name);

      expect(svg()?.childElementCount, name).toBeGreaterThan(0);
    }
  });
});
