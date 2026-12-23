import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { GroundedAnswer, ProblemDetails } from '../../core/api.types';
import { isDenial, toProblem } from '../../core/problem';
import { Session } from '../../core/session';
import { WorkbenchApi } from '../../core/workbench.api';
import { IconComponent } from '../../shared/ui/icon';
import { PageHeaderComponent } from '../../shared/ui/page-header';
import { AnswerCard } from './components/answer-card';
import { AskPanel } from './components/ask-panel';
import { LibraryPanel } from './components/library-panel';
import { Retrieving } from './components/retrieving';
import { TIPS } from './data/knowledge.data';

/**
 * Grounded question answering, with the document library beside it.
 *
 * Each column is shown only to callers permitted to use it: offering a box that is certain to be
 * refused reads as a broken system rather than a permission boundary.
 */
@Component({
  selector: 'app-knowledge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    PageHeaderComponent,
    IconComponent,
    AskPanel,
    AnswerCard,
    Retrieving,
    LibraryPanel,
  ],
  templateUrl: './knowledge.page.html',
  styleUrl: './knowledge.page.css',
})
export class KnowledgePage {
  private readonly api = inject(WorkbenchApi);
  protected readonly session = inject(Session);

  protected readonly tips = TIPS;
  protected readonly question = signal('');
  /** The question the current answer belongs to, so editing the box does not move highlights. */
  protected readonly asked = signal('');
  protected readonly busy = signal(false);
  protected readonly answer = signal<GroundedAnswer | null>(null);
  protected readonly problem = signal<ProblemDetails | null>(null);
  protected readonly isDenial = isDenial;

  protected readonly canQuery = computed(() => this.session.has('knowledge.read'));
  protected readonly canRead = computed(() => this.session.has('document.read'));
  protected readonly canWrite = computed(() => this.session.has('document.write'));
  protected readonly roleNames = computed(
    () => this.session.current()?.roles?.join(', ') ?? 'your role',
  );

  protected readonly library = rxResource({
    params: () => (this.canRead() ? true : undefined),
    stream: () => this.api.documents(),
  });
  protected readonly documents = computed(() =>
    this.library.hasValue() ? this.library.value().documents : [],
  );

  protected async ask(): Promise<void> {
    if (!this.question().trim() || this.busy() || !this.canQuery()) {
      return;
    }

    this.asked.set(this.question());
    this.busy.set(true);
    this.problem.set(null);
    this.answer.set(null);

    try {
      this.answer.set(await firstValueFrom(this.api.ask(this.question())));
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
    }
  }
}
