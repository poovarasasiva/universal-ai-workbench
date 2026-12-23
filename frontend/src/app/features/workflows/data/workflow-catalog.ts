import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Capability, WorkflowDefinition } from '../../../core/api.types';
import { Session } from '../../../core/session';
import { WorkbenchApi } from '../../../core/workbench.api';

/**
 * The lists that do not change while someone is signed in, fetched once rather than on every
 * visit, because the API allows each caller a limited number of requests a minute. A failed
 * request is not kept, so asking again retries it.
 */
@Injectable({ providedIn: 'root' })
export class WorkflowCatalog {
  private readonly api = inject(WorkbenchApi);
  private readonly session = inject(Session);

  private readonly cache = new Map<string, Promise<unknown>>();
  /** Whose answers the cache holds. Another sign-in may see different agents and tools. */
  private owner: string | null = null;

  definitions(): Promise<readonly WorkflowDefinition[]> {
    return this.once('definitions', () =>
      firstValueFrom(this.api.workflowDefinitions()).then((response) => response.workflows),
    );
  }

  capabilities(): Promise<readonly Capability[]> {
    return this.once('capabilities', () => firstValueFrom(this.api.capabilities()));
  }

  private once<T>(key: string, load: () => Promise<T>): Promise<T> {
    if (this.owner !== this.session.bearer()) {
      this.owner = this.session.bearer();
      this.cache.clear();
    }

    let result = this.cache.get(key) as Promise<T> | undefined;

    if (!result) {
      result = load();
      this.cache.set(key, result);
      result.catch(() => this.cache.delete(key));
    }

    return result;
  }
}
