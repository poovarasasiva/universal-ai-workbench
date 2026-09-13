import { Routes } from '@angular/router';

/**
 * Lazy-loaded so a page nobody opens costs nothing to load. The set is small, but the approvals
 * and workflow screens pull in polling logic that the chat screen has no use for.
 */
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'chat' },
  {
    path: 'chat',
    title: 'Chat',
    loadComponent: () => import('./pages/chat.page').then((m) => m.ChatPage),
  },
  {
    path: 'knowledge',
    title: 'Knowledge',
    loadComponent: () => import('./pages/knowledge.page').then((m) => m.KnowledgePage),
  },
  {
    path: 'workflows',
    title: 'Workflows',
    loadComponent: () => import('./pages/workflows.page').then((m) => m.WorkflowsPage),
  },
  {
    path: 'workflows/:id',
    title: 'Workflow run',
    loadComponent: () => import('./pages/workflow-detail.page').then((m) => m.WorkflowDetailPage),
  },
  {
    path: 'approvals',
    title: 'Approvals',
    loadComponent: () => import('./pages/approvals.page').then((m) => m.ApprovalsPage),
  },
  {
    path: 'capabilities',
    title: 'Capabilities',
    loadComponent: () => import('./pages/capabilities.page').then((m) => m.CapabilitiesPage),
  },
  { path: '**', redirectTo: 'chat' },
];
