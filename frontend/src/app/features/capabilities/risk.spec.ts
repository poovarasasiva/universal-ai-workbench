import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { riskLook } from './risk';
import { RiskIndicatorComponent } from './risk-indicator';

/**
 * Risk presentation.
 *
 * The requirement behind these tests is that risk must be comparable at a glance and must not
 * depend on colour alone. An administrator deciding what the platform may do is the last person
 * who should have to squint at four similar-length words to work out which one is dangerous.
 */
describe('risk', () => {
  const LEVELS = ['Read', 'LowRiskWrite', 'HighRiskWrite', 'Critical'];

  it('knows every risk level the server can send', () => {
    // Mirrors RiskLevel in Domain/Security. An unmapped level would render as "Unknown" with a
    // grey bar - the safest-looking presentation for what could be the most dangerous capability.
    for (const level of LEVELS) {
      expect(riskLook(level).label, level).not.toBe('Unknown');
    }
  });

  it('orders severity so the bar is comparable', () => {
    const severities = LEVELS.map((level) => riskLook(level).severity);

    expect(severities).toEqual([...severities].sort((a, b) => a - b));
    expect(new Set(severities).size).toBe(LEVELS.length);
  });

  it('replaces type names with phrases a person would say', () => {
    expect(riskLook('HighRiskWrite').label).toBe('High risk');
    expect(riskLook('LowRiskWrite').label).toBe('Low-risk write');

    for (const level of LEVELS) {
      expect(riskLook(level).label, level).not.toMatch(/[a-z][A-Z]/);
    }
  });

  it('says which levels need approval before they run', () => {
    expect(riskLook('HighRiskWrite').meaning).toMatch(/approval/i);
    expect(riskLook('Critical').meaning).toMatch(/approval/i);
    expect(riskLook('Read').meaning).not.toMatch(/approval/i);
  });

  it('treats an unrecognised level as visibly unknown rather than harmless', () => {
    const look = riskLook('SomethingNew');

    expect(look.label).toBe('Unknown');
    expect(look.icon).toBe('help');
  });

  describe('indicator', () => {
    @Component({
      imports: [RiskIndicatorComponent],
      template: `<app-risk-indicator [risk]="risk()" />`,
    })
    class Host {
      readonly risk = signal('Read');
    }

    it('carries severity without relying on colour', () => {
      const fixture = TestBed.createComponent(Host);
      fixture.componentInstance.risk.set('Critical');
      fixture.detectChanges();

      const element = fixture.nativeElement as HTMLElement;

      // Four segments, all filled for the highest level: legible in greyscale.
      expect(element.querySelectorAll('.seg')).toHaveLength(4);
      expect(element.querySelectorAll('.seg.on')).toHaveLength(4);
      expect(element.textContent).toContain('Critical');
    });

    it('fills fewer segments for a lower level', () => {
      const fixture = TestBed.createComponent(Host);
      fixture.componentInstance.risk.set('Read');
      fixture.detectChanges();

      expect((fixture.nativeElement as HTMLElement).querySelectorAll('.seg.on')).toHaveLength(1);
    });

    it('explains the level on hover', () => {
      const fixture = TestBed.createComponent(Host);
      fixture.componentInstance.risk.set('HighRiskWrite');
      fixture.detectChanges();

      const title = (fixture.nativeElement as HTMLElement)
        .querySelector('.risk')
        ?.getAttribute('title');

      expect(title).toMatch(/hard to reverse/i);
    });
  });
});
