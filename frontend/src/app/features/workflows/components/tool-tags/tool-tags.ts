import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Capability, CapabilityPolicyRow } from '../../../../core/api.types';
import { WorkbenchApi } from '../../../../core/workbench.api';
import { IconComponent } from '../../../../shared/ui/icon';
import { Modal } from '../../../../shared/ui/modal/modal';
import { WorkflowCatalog } from '../../data/workflow-catalog';

interface ToolDetail {
  readonly name: string;
  readonly loading: boolean;
  readonly capability?: Capability;
  readonly policy?: CapabilityPolicyRow;
}

const RISKS: Record<string, string> = {
  Read: 'Read only',
  LowRiskWrite: 'Low-risk change',
  HighRiskWrite: 'High-risk change',
  Critical: 'Critical',
};

/** Tools as tags. Clicking one shows what it does and what it takes to use it. */
@Component({
  selector: 'app-tool-tags',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, Modal],
  templateUrl: './tool-tags.html',
  styleUrl: './tool-tags.css',
})
export class ToolTags {
  readonly tools = input.required<readonly string[]>();

  protected readonly detail = signal<ToolDetail | null>(null);
  protected readonly risks = RISKS;

  private readonly api = inject(WorkbenchApi);
  private readonly catalog = inject(WorkflowCatalog);

  protected async show(name: string): Promise<void> {
    this.detail.set({ name, loading: true });

    // Either may fail; whatever arrives is shown.
    const [capabilities, policies] = await Promise.allSettled([
      this.catalog.capabilities(),
      firstValueFrom(this.api.capabilityAccess()),
    ]);

    if (this.detail()?.name !== name) {
      return;
    }

    this.detail.set({
      name,
      loading: false,
      capability:
        capabilities.status === 'fulfilled'
          ? capabilities.value.find((item) => item.name === name)
          : undefined,
      policy:
        policies.status === 'fulfilled'
          ? policies.value.capabilities.find((item) => item.name === name)
          : undefined,
    });
  }

  protected close(open: boolean): void {
    if (!open) {
      this.detail.set(null);
    }
  }
}
