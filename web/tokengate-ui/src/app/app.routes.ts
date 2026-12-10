import { Routes } from '@angular/router';
import { authGuard } from './core/auth.guard';
import { Shell } from './shell/shell';

export const routes: Routes = [
  {
    path: 'login',
    title: 'Sign in · TokenGate',
    loadComponent: () => import('./pages/login/login').then((m) => m.LoginPage),
  },
  {
    path: 'setup',
    title: 'First run · TokenGate',
    loadComponent: () => import('./pages/setup/setup').then((m) => m.SetupPage),
  },
  {
    path: '',
    component: Shell,
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'overview' },
      {
        path: 'overview',
        title: 'Overview · TokenGate',
        loadComponent: () => import('./pages/overview/overview').then((m) => m.OverviewPage),
      },
      {
        path: 'spend',
        title: 'Spend · TokenGate',
        loadComponent: () => import('./pages/spend/spend').then((m) => m.SpendPage),
      },
      {
        path: 'cache-routing',
        title: 'Cache & routing · TokenGate',
        loadComponent: () =>
          import('./pages/cache-routing/cache-routing').then((m) => m.CacheRoutingPage),
      },
      {
        path: 'requests',
        title: 'Requests · TokenGate',
        loadComponent: () => import('./pages/requests/requests').then((m) => m.RequestsPage),
      },
      {
        path: 'evaluations',
        title: 'Evaluations · TokenGate',
        loadComponent: () =>
          import('./pages/evaluations/evaluations').then((m) => m.EvaluationsPage),
      },
      {
        path: 'budgets',
        title: 'Budgets · TokenGate',
        loadComponent: () => import('./pages/budgets/budgets').then((m) => m.BudgetsPage),
      },
      {
        path: 'access',
        title: 'Tenants & teams · TokenGate',
        loadComponent: () => import('./pages/access/access').then((m) => m.AccessPage),
      },
      {
        path: 'audit',
        title: 'Audit log · TokenGate',
        loadComponent: () => import('./pages/audit/audit').then((m) => m.AuditPage),
      },
      {
        path: 'settings',
        title: 'Settings · TokenGate',
        loadComponent: () => import('./pages/settings/settings').then((m) => m.SettingsPage),
      },
    ],
  },
  { path: '**', redirectTo: 'overview' },
];
