import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { ApiService } from '../core/api.service';
import { dateTime } from '../core/format';
import { SessionService } from '../core/session.service';
import { ThemeService } from '../core/theme.service';
import { Icon, IconName } from '../shared/icon';

interface NavItem {
  path: string;
  label: string;
  icon: IconName;
  hint: string;
}

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell {
  readonly session = inject(SessionService);
  readonly theme = inject(ThemeService);
  private readonly router = inject(Router);
  private readonly api = inject(ApiService);
  readonly gatewayVersion = signal('');

  constructor() {
    this.api.health().subscribe({
      next: (health) => this.gatewayVersion.set(health.version),
      error: () => this.gatewayVersion.set(''),
    });
  }

  readonly nav: NavItem[] = [
    { path: 'overview', label: 'Overview', icon: 'overview', hint: 'Spend and usage' },
    { path: 'spend', label: 'Spend breakdown', icon: 'spend', hint: 'Teams, apps, models' },
    { path: 'cache-routing', label: 'Cache & routing', icon: 'database', hint: 'Hits, routes' },
    { path: 'requests', label: 'Requests', icon: 'list', hint: 'Explorer' },
    { path: 'evaluations', label: 'Evaluations', icon: 'activity', hint: 'Quality and A/B' },
    { path: 'budgets', label: 'Budgets & alerts', icon: 'wallet', hint: 'Limits' },
    { path: 'access', label: 'Tenants & teams', icon: 'key', hint: 'Ownership' },
    { path: 'audit', label: 'Audit log', icon: 'list', hint: 'Every change' },
    { path: 'settings', label: 'Settings', icon: 'settings', hint: 'Keys, pricing, routing' },
  ];

  readonly sidebarOpen = signal(false);
  readonly accountOpen = signal(false);
  readonly dateTime = dateTime;

  readonly roleLabel = () => {
    const role = this.session.role();
    return role === 'admin' ? 'Admin' : role === 'viewer' ? 'Viewer' : 'Gateway';
  };

  toggleSidebar(): void {
    this.sidebarOpen.update((open) => !open);
  }

  closeSidebar(): void {
    this.sidebarOpen.set(false);
  }

  openAccount(): void {
    this.accountOpen.set(true);
  }

  signOut(): void {
    this.accountOpen.set(false);
    this.session.clear();
    void this.router.navigate(['/login']);
  }

  switchKey(): void {
    this.accountOpen.set(false);
    this.session.clear();
    void this.router.navigate(['/login']);
  }
}
