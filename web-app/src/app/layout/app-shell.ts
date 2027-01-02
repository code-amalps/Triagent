import { Component, OnDestroy, computed, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { AuthStore } from '../core/auth/auth.store';
import { ErrorStore } from '../core/errors/error.store';
import { ExecutionRealtimeService } from '../core/realtime/execution-realtime.service';

@Component({
  selector: 'app-shell',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  template: `
    <div class="app-frame">
      <aside class="side-nav" aria-label="Main navigation">
        <a class="brand" routerLink="/dashboard" aria-label="Triagent dashboard">
          <span class="brand-mark" aria-hidden="true">T</span><span>triagent</span>
        </a>
        <div class="workspace-label">WORKSPACE</div>
        <nav>
          @for (item of visibleLinks(); track item.path) {
            <a class="nav-link" [routerLink]="item.path" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: item.path === '/dashboard' }">
              <span class="nav-symbol" aria-hidden="true">{{ item.icon }}</span>{{ item.label }}
            </a>
          }
        </nav>
        <div class="side-footer"><span class="online-dot"></span> Development workspace</div>
      </aside>

      <main class="main-column">
        <header class="topbar">
          <div class="breadcrumbs"><span>Workspace</span><span aria-hidden="true">/</span><strong>{{ currentSection() }}</strong></div>
          <div class="topbar-actions">
            <button class="theme-button" type="button" (click)="toggleTheme()" [attr.aria-label]="theme() === 'dark' ? 'Use light theme' : 'Use dark theme'">
              <span class="theme-glyph" aria-hidden="true">{{ theme() === 'dark' ? '☼' : '◐' }}</span><span>{{ theme() === 'dark' ? 'Light' : 'Dark' }}</span>
            </button>
            <div class="user-menu"><span class="avatar">{{ initials() }}</span><span class="user-copy"><strong>{{ auth.user()?.displayName }}</strong><small>{{ auth.user()?.role }}</small></span></div>
            <button class="sign-out" type="button" (click)="signOut()">Sign out</button>
          </div>
        </header>
        @if (errors.message()) {
          <div class="global-alert" role="alert"><span>{{ errors.message() }}</span><button type="button" (click)="errors.clear()" aria-label="Dismiss notification">Dismiss</button></div>
        }
        <section class="page-content"><router-outlet /></section>
      </main>
    </div>
  `,
  styles: [`
    :host { display:block; min-height:100vh; }
    .app-frame { min-height:100vh; display:grid; grid-template-columns:248px minmax(0,1fr); background:var(--app-bg); color:var(--text-primary); }
    .side-nav { display:flex; flex-direction:column; gap:1.5rem; padding:1.25rem 1rem; background:var(--surface-raised); border-right:1px solid var(--border); }
    .brand { display:flex; align-items:center; gap:.7rem; color:var(--text-primary); text-decoration:none; font-weight:700; font-size:1.12rem; letter-spacing:-.03em; padding:.25rem .5rem; }
    .brand-mark { display:grid; place-items:center; width:2rem; height:2rem; border-radius:.55rem; color:#071a1b; background:var(--accent); font-size:1rem; }
    .workspace-label { padding:0 .65rem; color:var(--text-muted); font-size:.67rem; font-weight:700; letter-spacing:.1em; }
    nav { display:grid; gap:.25rem; }
    .nav-link { display:flex; align-items:center; gap:.75rem; color:var(--text-secondary); text-decoration:none; border-radius:.5rem; min-height:2.75rem; padding:0 .7rem; font-size:.9rem; }
    .nav-link:hover,.nav-link.active { color:var(--text-primary); background:var(--nav-active); }
    .nav-link.active { box-shadow:inset 2px 0 var(--accent); }
    .nav-symbol { width:1.2rem; color:var(--text-muted); text-align:center; font-size:.8rem; }
    .side-footer { margin-top:auto; display:flex; align-items:center; gap:.55rem; border-top:1px solid var(--border); padding:.9rem .45rem .15rem; font-size:.72rem; color:var(--text-muted); }
    .online-dot { width:.45rem; height:.45rem; border-radius:50%; background:var(--good); }
    .main-column { min-width:0; }
    .topbar { height:4.25rem; display:flex; align-items:center; justify-content:space-between; gap:1rem; padding:0 2rem; border-bottom:1px solid var(--border); background:var(--surface); }
    .breadcrumbs { display:flex; gap:.65rem; color:var(--text-muted); font-size:.83rem; align-items:center; }
    .breadcrumbs strong { color:var(--text-primary); font-weight:600; }
    .topbar-actions { display:flex; align-items:center; gap:.85rem; }
    .theme-glyph { margin-right:.25rem; font-size:1rem; }
    .user-menu { display:flex; align-items:center; gap:.6rem; border-left:1px solid var(--border); padding-left:.9rem; }
    .avatar { display:grid; place-items:center; width:2rem; height:2rem; border-radius:50%; color:var(--accent); background:var(--accent-soft); font-size:.72rem; font-weight:700; }
    .user-copy { display:grid; gap:.1rem; font-size:.76rem; }.user-copy small { color:var(--text-muted); font-size:.67rem; }
    .sign-out { color:var(--text-secondary); font-size:.78rem; }
    .page-content { max-width:1440px; margin:0 auto; padding:2rem; }
    .global-alert { display:flex; justify-content:space-between; gap:1rem; padding:.75rem 2rem; color:var(--danger); background:var(--danger-soft); border-bottom:1px solid var(--border); }
    .global-alert button { border:0; background:none; color:inherit; font:inherit; font-weight:600; cursor:pointer; }
    @media(max-width:800px) { .app-frame { grid-template-columns:1fr; } .side-nav { padding:.65rem; border-right:0; border-bottom:1px solid var(--border); gap:.6rem; } nav { display:flex; overflow-x:auto; } .nav-link { flex:none; min-height:2.4rem; } .workspace-label,.side-footer { display:none; } .topbar { padding:0 1rem; } .page-content { padding:1.25rem 1rem; } .user-copy,.sign-out { display:none; } }
    @media(max-width:420px) { .breadcrumbs span:first-child { display:none; } .theme-button span { display:none; } .topbar-actions { gap:.4rem; } }
  `]
})
export class AppShell implements OnDestroy {
  readonly theme = signal<'dark' | 'light'>(this.readTheme());
  readonly activePath = signal('');
  readonly links = [
    { label: 'Dashboard', path: '/dashboard', icon: '▦', role: 'Viewer' },
    { label: 'Tickets', path: '/tickets', icon: '▤', role: 'Viewer' },
    { label: 'Executions', path: '/executions', icon: '▷', role: 'Viewer' },
    { label: 'Approvals', path: '/approvals', icon: '✓', role: 'Approver' },
    { label: 'Knowledge base', path: '/knowledge-base', icon: '◫', role: 'Operator' },
    { label: 'Agents', path: '/agents', icon: '◎', role: 'Operator' },
    { label: 'Connectors', path: '/connectors', icon: '↗', role: 'Operator' },
    { label: 'Users', path: '/users', icon: '♙', role: 'Admin' },
    { label: 'Jobs', path: '/admin/jobs', icon: '↻', role: 'Admin' },
    { label: 'Settings', path: '/settings', icon: '⚙', role: 'Admin' },
  ] as const;
  readonly visibleLinks = computed(() => this.links.filter(item => this.auth.hasRole(item.role)));
  readonly currentSection = computed(() => {
    const path = this.activePath();
    const match = this.links.find(item => item.path === path || (item.path !== '/dashboard' && path.startsWith(`${item.path}/`)));
    return match?.label ?? 'Dashboard';
  });
  readonly initials = computed(() => (this.auth.user()?.displayName ?? 'User').split(/\s+/).slice(0, 2).map(part => part[0]).join('').toUpperCase());

  constructor(readonly auth: AuthStore, readonly errors: ErrorStore, router: Router, private readonly realtime: ExecutionRealtimeService) {
    this.applyTheme(this.theme());
    this.activePath.set(router.url);
    router.events.pipe(filter((event): event is NavigationEnd => event instanceof NavigationEnd)).subscribe(event => this.activePath.set(event.urlAfterRedirects));
    void this.realtime.connect();
  }

  ngOnDestroy(): void {
    void this.realtime.disconnect();
  }

  toggleTheme(): void {
    const next = this.theme() === 'dark' ? 'light' : 'dark';
    this.theme.set(next);
    localStorage.setItem('triagent-theme', next);
    this.applyTheme(next);
  }

  signOut(): void {
    void this.realtime.disconnect();
    this.auth.clear();
    globalThis.location.assign('/login');
  }

  private readTheme(): 'dark' | 'light' {
    const saved = typeof localStorage === 'undefined' ? null : localStorage.getItem('triagent-theme');
    return saved === 'light' ? 'light' : 'dark';
  }

  private applyTheme(theme: 'dark' | 'light'): void {
    document.documentElement.classList.toggle('theme-light', theme === 'light');
    document.documentElement.classList.toggle('theme-dark', theme === 'dark');
  }
}
