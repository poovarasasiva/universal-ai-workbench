import { Routes } from '@angular/router';
import { signedIn, signedOut } from './core/auth.guard';

/**
 * Every screen is lazy-loaded, so a page nobody opens costs nothing to download. The set is small,
 * but the chat screen pulls in streaming and the workflow screens pull in polling, and neither has
 * any use for the other.
 *
 * The guards are routing courtesy, not security - see auth.guard.ts.
 */
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'chat' },
  {
    path: 'sign-in',
    title: 'Sign in - AI Workbench',
    canActivate: [signedOut],
    loadComponent: () => import('./features/auth/sign-in.page').then((m) => m.SignInPage),
  },
  {
    path: 'chat',
    title: 'Chat - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () => import('./features/chat/chat.page').then((m) => m.ChatPage),
  },
  {
    path: 'knowledge',
    title: 'Knowledge - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () => import('./features/knowledge/knowledge.page').then((m) => m.KnowledgePage),
  },
  {
    path: 'workflows',
    title: 'Workflows - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () => import('./features/workflows/workflows.page').then((m) => m.WorkflowsPage),
  },
  {
    path: 'workflows/:id',
    title: 'Workflow run - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () =>
      import('./features/workflows/workflow-detail.page').then((m) => m.WorkflowDetailPage),
  },
  {
    path: 'approvals',
    title: 'Approvals - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () => import('./features/approvals/approvals.page').then((m) => m.ApprovalsPage),
  },
  {
    path: 'usage',
    title: 'Usage - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () => import('./features/usage/usage.page').then((m) => m.UsagePage),
  },
  {
    path: 'capabilities',
    title: 'Capabilities - AI Workbench',
    canActivate: [signedIn],
    loadComponent: () =>
      import('./features/capabilities/capabilities.page').then((m) => m.CapabilitiesPage),
  },
  { path: '**', redirectTo: 'chat' },
];
