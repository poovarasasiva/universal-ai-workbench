import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { SignInPage } from './sign-in.page';
import { Session } from '../../core/session';

/**
 * Sign-in.
 *
 * The behaviour worth pinning is what happens when things go wrong: an unreachable API should say
 * so in words someone can act on, and a failed attempt must leave the form usable rather than
 * stuck behind a disabled button.
 */
describe('SignInPage', () => {
  let signIn: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    signIn = vi.fn(() => Promise.resolve());

    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: Session, useValue: { signIn } }],
    });
  });

  const render = () => {
    const fixture = TestBed.createComponent(SignInPage);
    fixture.detectChanges();
    return fixture;
  };

  const element = (fixture: ReturnType<typeof render>) => fixture.nativeElement as HTMLElement;

  it('offers every role the issuer will mint', () => {
    const roles = element(render()).querySelectorAll('button.role');

    expect(roles).toHaveLength(5);
  });

  it('shows all roles at once rather than hiding them behind a select', () => {
    // The point of this screen during development is comparing what roles can do - signing in as
    // Analyst, being refused, then signing in again as Admin.
    const rendered = element(render()).textContent ?? '';

    expect(rendered).toContain('May request a high-risk action');
    expect(rendered).toContain('May approve one');
  });

  it('marks exactly one role as chosen', () => {
    const picked = element(render()).querySelectorAll('button.role.picked');

    expect(picked).toHaveLength(1);
    expect(picked[0].getAttribute('aria-checked')).toBe('true');
  });

  it('changes the selection when another role is clicked', () => {
    const fixture = render();
    const roles = element(fixture).querySelectorAll('button.role');

    (roles[0] as HTMLButtonElement).click();
    fixture.detectChanges();

    const picked = element(fixture).querySelectorAll('button.role.picked');

    expect(picked).toHaveLength(1);
    expect(picked[0].textContent).toContain('Viewer');
  });

  it('signs in with the values on the form', async () => {
    const fixture = render();

    (element(fixture).querySelector('button.submit') as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(signIn).toHaveBeenCalledWith('acme', 'alice', ['Admin']);
  });

  it('refuses to submit an empty tenant', () => {
    const fixture = render();
    const input = element(fixture).querySelector('#tenant') as HTMLInputElement;

    input.value = '';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    const submit = element(fixture).querySelector('button.submit') as HTMLButtonElement;

    expect(submit.disabled).toBe(true);
  });

  it('names the likely cause when the API cannot be reached', async () => {
    // Locally that is almost always "the API is not running", and saying so is more useful than
    // reporting a status code the reader has to interpret.
    signIn.mockRejectedValue(new Error('connection refused'));

    const fixture = render();
    (element(fixture).querySelector('button.submit') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element(fixture).textContent).toContain('Could not reach the API');
    expect(element(fixture).textContent).toContain('5080');
  });

  it('leaves the form usable after a failure', async () => {
    // A sign-in screen stuck on "Signing in..." after an error is a dead end that needs a reload.
    signIn.mockRejectedValue(new Error('nope'));

    const fixture = render();
    (element(fixture).querySelector('button.submit') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    const submit = element(fixture).querySelector('button.submit') as HTMLButtonElement;

    expect(submit.disabled).toBe(false);
    expect(submit.textContent).toContain('Sign in');
  });

  it('sends the caller to chat on success', async () => {
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    const fixture = render();
    (element(fixture).querySelector('button.submit') as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(navigate).toHaveBeenCalledWith('/chat');
  });
});
