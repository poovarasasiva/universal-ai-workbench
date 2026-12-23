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

  const click = (fixture: ReturnType<typeof render>, selector: string, index = 0) => {
    (element(fixture).querySelectorAll(selector)[index] as HTMLElement).click();
    fixture.detectChanges();
  };

  /** "Use another account" is the last row of the picker. */
  const customForm = () => {
    const fixture = render();
    click(fixture, 'button.another');
    return fixture;
  };

  it('offers ready-made accounts with their role and tenant', () => {
    const rows = element(render()).querySelectorAll('button.account:not(.another)');

    expect(rows).toHaveLength(5);
    expect(rows[0].textContent).toContain('Admin');
    expect(rows[0].textContent).toContain('acme');
  });

  it('signs in with one click on an account', async () => {
    const fixture = render();
    click(fixture, 'button.account');
    await fixture.whenStable();

    expect(signIn).toHaveBeenCalledWith('acme', 'alice', ['Admin']);
  });

  it('offers every role the issuer will mint', () => {
    const fixture = customForm();
    click(fixture, 'app-select .trigger');

    expect(element(fixture).querySelectorAll('li[role="option"]')).toHaveLength(5);
    expect(element(fixture).textContent).toContain('May request a high-risk action');
  });

  it('signs in with the values on the form', async () => {
    const fixture = customForm();
    click(fixture, 'app-select .trigger');
    click(fixture, 'li[role="option"]', 0);
    click(fixture, 'button.submit');
    await fixture.whenStable();

    expect(signIn).toHaveBeenCalledWith('acme', 'alice', ['Viewer']);
  });

  it('refuses to submit an empty tenant', () => {
    const fixture = customForm();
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

    const fixture = customForm();
    (element(fixture).querySelector('button.submit') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element(fixture).textContent).toContain('Could not reach the API');
    expect(element(fixture).textContent).toContain('5080');
  });

  it('leaves the form usable after a failure', async () => {
    // A sign-in screen stuck on "Signing in..." after an error is a dead end that needs a reload.
    signIn.mockRejectedValue(new Error('nope'));

    const fixture = customForm();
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

    const fixture = customForm();
    (element(fixture).querySelector('button.submit') as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(navigate).toHaveBeenCalledWith('/chat');
  });
});
