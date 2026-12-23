import { ChangeDetectionStrategy, Component } from '@angular/core';
import { IconComponent } from '../../../shared/ui/icon';
import { FLOW, GUARANTEES, MODULES } from '../data/showcase.data';

/** What the product does, beside the account picker on wide screens. */
@Component({
  selector: 'app-sign-in-showcase',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  templateUrl: './showcase.html',
  styleUrl: './showcase.css',
})
export class SignInShowcase {
  protected readonly flow = FLOW;
  protected readonly modules = MODULES;
  protected readonly guarantees = GUARANTEES;
}
