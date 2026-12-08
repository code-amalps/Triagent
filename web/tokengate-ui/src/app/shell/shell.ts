import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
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
  imports: [RouterOutlet, RouterLink, RouterLinkActive, FormsModule, Icon],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell {
  readonly session = inject(SessionService);
  readonly theme = inject(ThemeService);

  readonly nav: NavItem[] = [
    { path: 'overview', label: 'Overview', icon: 'overview', hint: 'Spend and usage' },
    { path: 'spend', label: 'Spend breakdown', icon: 'spend', hint: 'Teams, apps, models' },
    { path: 'cache-routing', label: 'Cache & routing', icon: 'database', hint: 'Hits, routes' },
    { path: 'requests', label: 'Requests', icon: 'list', hint: 'Explorer' },
    { path: 'budgets', label: 'Budgets & alerts', icon: 'wallet', hint: 'Limits' },
    { path: 'settings', label: 'Settings', icon: 'settings', hint: 'Keys, pricing, routing' },
  ];

  readonly sidebarOpen = signal(false);
  readonly keyOpen = signal(false);
  readonly keyDraft = signal('');

  toggleSidebar(): void {
    this.sidebarOpen.update((open) => !open);
  }

  closeSidebar(): void {
    this.sidebarOpen.set(false);
  }

  openKeyDialog(): void {
    this.keyDraft.set(this.session.adminKey());
    this.keyOpen.set(true);
  }

  saveKey(): void {
    this.session.save(this.keyDraft());
    this.keyOpen.set(false);
    window.location.reload();
  }

  resetKey(): void {
    this.session.resetToDev();
    this.keyOpen.set(false);
    window.location.reload();
  }
}
