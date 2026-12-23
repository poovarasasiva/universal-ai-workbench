import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  linkedSignal,
} from '@angular/core';
import { GroundedAnswer } from '../../../core/api.types';
import { Collapse } from '../../../shared/ui/collapse';
import { IconComponent } from '../../../shared/ui/icon';
import { splitReferences } from '../data/highlight';
import { SourceRow } from './source-row';

/**
 * An answer with its provenance. Citations carry the document version, because a citation to a
 * policy that has since been revised cannot otherwise be checked.
 */
@Component({
  selector: 'app-answer-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Collapse, IconComponent, SourceRow],
  templateUrl: './answer-card.html',
  styleUrl: './answer-card.css',
})
export class AnswerCard {
  readonly answer = input.required<GroundedAnswer>();
  readonly question = input('');

  /** Which cited sources are open, and whether the consulted group is. Reset per answer. */
  protected readonly opened = linkedSignal<GroundedAnswer, ReadonlySet<number>>({
    source: this.answer,
    computation: () => new Set(),
  });
  protected readonly showConsulted = linkedSignal({
    source: this.answer,
    computation: () => false,
  });

  protected readonly context = computed(() => `${this.question()} ${this.answer().answer}`);
  protected readonly parts = computed(() =>
    splitReferences(
      this.answer().answer,
      new Set(this.answer().citations.map((citation) => citation.index)),
    ),
  );

  protected setOpen(index: number, open: boolean): void {
    this.opened.update((current) => {
      const next = new Set(current);
      open ? next.add(index) : next.delete(index);
      return next;
    });
  }
}
