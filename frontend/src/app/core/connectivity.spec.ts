import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Connectivity } from './connectivity';

describe('Connectivity', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('stays online when the server answers the probe', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true })));
    const connectivity = TestBed.inject(Connectivity);

    await connectivity.check();

    expect(connectivity.connection()).toBe('online');
  });

  it('reports an unreachable server, then recovers', async () => {
    const probe = vi.fn(async () => ({ ok: false }));
    vi.stubGlobal('fetch', probe);
    const connectivity = TestBed.inject(Connectivity);

    await connectivity.check();
    expect(connectivity.connection()).toBe('unreachable');

    probe.mockResolvedValue({ ok: true });
    await connectivity.check();
    expect(connectivity.connection()).toBe('online');
  });
});
