import { Routes } from '@angular/router';
import { Shell } from './shell/shell';

export const routes: Routes = [
  {
    path: '',
    component: Shell,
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
        path: 'budgets',
        title: 'Budgets · TokenGate',
        loadComponent: () => import('./pages/budgets/budgets').then((m) => m.BudgetsPage),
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
