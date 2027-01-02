import { Routes } from '@angular/router';
import { authGuard, roleGuard } from './core/auth/auth.guard';
import { AppShell } from './layout/app-shell';

export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./features/auth/login-page').then(module => module.LoginPage) },
  {
    path: '', component: AppShell, canActivate: [authGuard], children: [
      { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
      { path: 'dashboard', loadComponent: () => import('./features/dashboard/dashboard-page').then(module => module.DashboardPage), data: { minRole: 'Viewer' }, canActivate: [roleGuard] },
      { path: 'tickets', loadComponent: () => import('./features/resources/resource-list-page').then(module => module.ResourceListPage), data: { kind: 'tickets', minRole: 'Viewer' }, canActivate: [roleGuard] },
      { path: 'tickets/:id', loadComponent: () => import('./features/tickets/ticket-detail-page').then(module => module.TicketDetailPage), data: { minRole: 'Viewer' }, canActivate: [roleGuard] },
      { path: 'executions', loadComponent: () => import('./features/executions/executions-list-page').then(module => module.ExecutionsListPage), data: { minRole: 'Viewer' }, canActivate: [roleGuard] },
      { path: 'executions/:id', loadComponent: () => import('./features/executions/execution-timeline-page').then(module => module.ExecutionTimelinePage), data: { minRole: 'Viewer' }, canActivate: [roleGuard] },
      { path: 'approvals', loadComponent: () => import('./features/approvals/approval-center-page').then(module => module.ApprovalCenterPage), data: { minRole: 'Approver' }, canActivate: [roleGuard] },
      { path: 'knowledge-base', loadComponent: () => import('./features/resources/resource-list-page').then(module => module.ResourceListPage), data: { kind: 'knowledge', minRole: 'Operator' }, canActivate: [roleGuard] },
      { path: 'agents', loadComponent: () => import('./features/resources/resource-list-page').then(module => module.ResourceListPage), data: { kind: 'agents', minRole: 'Operator' }, canActivate: [roleGuard] },
      { path: 'connectors', loadComponent: () => import('./features/connectors/connectors-page').then(module => module.ConnectorsPage), data: { minRole: 'Operator' }, canActivate: [roleGuard] },
      { path: 'users', loadComponent: () => import('./features/resources/resource-list-page').then(module => module.ResourceListPage), data: { kind: 'users', minRole: 'Admin' }, canActivate: [roleGuard] },
      { path: 'admin/jobs', loadComponent: () => import('./features/admin/admin-jobs-page').then(module => module.AdminJobsPage), data: { minRole: 'Admin' }, canActivate: [roleGuard] },
      { path: 'settings', loadComponent: () => import('./features/settings/settings-page').then(module => module.SettingsPage), data: { minRole: 'Admin' }, canActivate: [roleGuard] },
    ]
  },
  { path: '**', redirectTo: 'dashboard' }
];
