import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { agentsGet } from '../../core/api/generated/fn/triagent-api/agents-get';
import { kbArticlesGet } from '../../core/api/generated/fn/triagent-api/kb-articles-get';
import { ticketsGet } from '../../core/api/generated/fn/triagent-api/tickets-get';
import { ticketsIdRunPost } from '../../core/api/generated/fn/triagent-api/tickets-id-run-post';
import { usersGet } from '../../core/api/generated/fn/triagent-api/users-get';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { AgentResponse } from '../../core/api/generated/models/agent-response';
import { KnowledgeArticleResponse } from '../../core/api/generated/models/knowledge-article-response';
import { TicketResponse } from '../../core/api/generated/models/ticket-response';
import { UserResponse } from '../../core/api/generated/models/user-response';
import { AuthStore } from '../../core/auth/auth.store';
import { ResourceTableComponent, TableRow } from '../../shared/resource-table';

type ResourceKind = 'tickets' | 'knowledge' | 'agents' | 'users';
interface ResourceDefinition { readonly title: string; readonly eyebrow: string; readonly description: string; readonly columns: ReadonlyArray<string>; }
const definitions: Readonly<Record<ResourceKind, ResourceDefinition>> = {
  tickets: { title: 'Tickets', eyebrow: 'SUPPORT QUEUE', description: 'Review incoming support requests and their current status.', columns: ['Subject', 'Customer', 'Status', 'Category', 'Updated'] },
  knowledge: { title: 'Knowledge base', eyebrow: 'REFERENCE', description: 'Browse the guidance available to support agents.', columns: ['Article', 'Topics', 'Updated'] },
  agents: { title: 'Agents', eyebrow: 'AUTOMATION', description: 'Review the configured support agents and their allowed tools.', columns: ['Agent', 'Model', 'Tools', 'Version', 'State'] },
  users: { title: 'Users', eyebrow: 'ACCESS', description: 'Workspace members and their assigned roles.', columns: ['Name', 'Email', 'Role', 'State', 'Added'] },
};

@Component({
  selector: 'app-resource-list-page',
  imports: [ResourceTableComponent],
  template: `
    <header class="page-heading"><div><p class="eyebrow">{{ definition.eyebrow }}</p><h1>{{ definition.title }}</h1><p class="subheading">{{ definition.description }}</p></div><span class="record-count">{{ countLabel() }}</span></header>
    @if (actionError()) { <p class="action-error" role="alert">{{ actionError() }}</p> }
    <app-resource-table [columns]="definition.columns" [rows]="rows()" [loading]="loading()" [error]="loadError()" (action)="onAction($event)" />
    <p class="page-footnote">Showing the latest {{ definition.title.toLowerCase() }} from this tenant.</p>
  `,
  styles: [`
    :host { display:block; }.page-heading { display:flex; align-items:flex-end; justify-content:space-between; gap:1rem; margin:0 0 1.3rem; }.eyebrow { margin:0 0 .45rem; color:var(--accent); font-size:.66rem; font-weight:700; letter-spacing:.12em; }h1 { margin:0; font-size:1.8rem; letter-spacing:-.045em; }.subheading { margin:.5rem 0 0; color:var(--text-secondary); font-size:.86rem; }.record-count { color:var(--text-muted); font-size:.74rem; padding:.45rem .65rem; border:1px solid var(--border); border-radius:.4rem; }.page-footnote { margin:.75rem 0; color:var(--text-muted); font-size:.7rem; }
    .action-error { margin:0 0 .9rem; padding:.65rem .85rem; border:1px solid color-mix(in srgb,var(--danger) 40%,transparent); border-radius:.45rem; color:var(--danger); background:var(--danger-soft); font-size:.8rem; }
    @media(max-width:520px) { .page-heading { align-items:flex-start; flex-direction:column; } }
  `]
})
export class ResourceListPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthStore);
  readonly kind = this.route.snapshot.data['kind'] as ResourceKind;
  readonly definition = definitions[this.kind];
  readonly rows = signal<ReadonlyArray<TableRow>>([]);
  readonly loading = signal(true);
  readonly loadError = signal(false);
  readonly busyKey = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly countLabel = computed(() => `${this.rows().length} records`);
  readonly canRunTickets = computed(() => this.kind === 'tickets' && this.auth.hasRole('Operator'));

  ngOnInit(): void { void this.load(); }

  async onAction(key: string): Promise<void> {
    if (this.kind !== 'tickets' || !this.canRunTickets() || this.busyKey()) return;
    this.busyKey.set(key);
    this.actionError.set(null);
    try {
      const { body } = await firstValueFrom(ticketsIdRunPost(this.http, this.api.rootUrl, { id: key, body: { agentId: null } }));
      await this.router.navigate(['/executions', body.executionId]);
    } catch {
      this.actionError.set('The execution could not be started. Close the running execution or try again.');
    } finally {
      this.busyKey.set(null);
    }
  }

  private async load(): Promise<void> {
    try {
      const params = { Page: 1, PageSize: 25 };
      if (this.kind === 'tickets') {
        const response = await firstValueFrom(ticketsGet(this.http, this.api.rootUrl, params));
        const operator = this.canRunTickets();
        this.rows.set(response.body.items.map((ticket: TicketResponse) => ({
          key: ticket.id,
          link: `/tickets/${ticket.id}`,
          cells: [ticket.subject, ticket.customerEmail, ticket.status, ticket.category ?? 'Uncategorized', this.formatDate(ticket.updatedAt)],
          action: operator ? { label: this.busyKey() === ticket.id ? 'Starting...' : 'Run agent', disabled: this.busyKey() !== null } : undefined,
        })));
      } else if (this.kind === 'knowledge') {
        const response = await firstValueFrom(kbArticlesGet(this.http, this.api.rootUrl, params));
        this.rows.set(response.body.items.map((article: KnowledgeArticleResponse) => ({
          key: article.id,
          cells: [article.title, article.tags.join(', '), this.formatDate(article.updatedAt)]
        })));
      } else if (this.kind === 'agents') {
        const response = await firstValueFrom(agentsGet(this.http, this.api.rootUrl, params));
        this.rows.set(response.body.items.map((agent: AgentResponse) => ({
          key: agent.id,
          cells: [agent.name, agent.model, `${agent.allowedTools.length} tools`, `v${agent.version}`, agent.isEnabled ? 'Enabled' : 'Paused']
        })));
      } else {
        const response = await firstValueFrom(usersGet(this.http, this.api.rootUrl, params));
        this.rows.set(response.body.items.map((user: UserResponse) => ({
          key: user.id,
          cells: [user.displayName, user.email, user.role, user.isActive ? 'Active' : 'Inactive', this.formatDate(user.createdAt)]
        })));
      }
    } catch {
      this.rows.set([]);
      this.loadError.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  private formatDate(value: string): string {
    const date = new Date(value);
    return Number.isNaN(date.valueOf()) ? '-' : new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' }).format(date);
  }
}
