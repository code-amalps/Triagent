import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { agentsGet } from '../../core/api/generated/fn/triagent-api/agents-get';
import { kbArticlesGet } from '../../core/api/generated/fn/triagent-api/kb-articles-get';
import { ticketsGet } from '../../core/api/generated/fn/triagent-api/tickets-get';
import { usersGet } from '../../core/api/generated/fn/triagent-api/users-get';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { AgentResponse } from '../../core/api/generated/models/agent-response';
import { KnowledgeArticleResponse } from '../../core/api/generated/models/knowledge-article-response';
import { TicketResponse } from '../../core/api/generated/models/ticket-response';
import { UserResponse } from '../../core/api/generated/models/user-response';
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
    <app-resource-table [columns]="definition.columns" [rows]="rows()" [loading]="loading()" [error]="loadError()" />
    <p class="page-footnote">Showing the latest {{ definition.title.toLowerCase() }} from this tenant.</p>
  `,
  styles: [`
    :host { display:block; }.page-heading { display:flex; align-items:flex-end; justify-content:space-between; gap:1rem; margin:0 0 1.3rem; }.eyebrow { margin:0 0 .45rem; color:var(--accent); font-size:.66rem; font-weight:700; letter-spacing:.12em; }h1 { margin:0; font-size:1.8rem; letter-spacing:-.045em; }.subheading { margin:.5rem 0 0; color:var(--text-secondary); font-size:.86rem; }.record-count { color:var(--text-muted); font-size:.74rem; padding:.45rem .65rem; border:1px solid var(--border); border-radius:.4rem; }.page-footnote { margin:.75rem 0; color:var(--text-muted); font-size:.7rem; }
    @media(max-width:520px) { .page-heading { align-items:flex-start; flex-direction:column; } }
  `]
})
export class ResourceListPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  private readonly route = inject(ActivatedRoute);
  readonly kind = this.route.snapshot.data['kind'] as ResourceKind;
  readonly definition = definitions[this.kind];
  readonly rows = signal<ReadonlyArray<TableRow>>([]);
  readonly loading = signal(true);
  readonly loadError = signal(false);
  readonly countLabel = computed(() => `${this.rows().length} records`);

  ngOnInit(): void { void this.load(); }

  private async load(): Promise<void> {
    try {
      const params = { Page: 1, PageSize: 25 };
      if (this.kind === 'tickets') {
        const response = await firstValueFrom(ticketsGet(this.http, this.api.rootUrl, params));
        this.rows.set(response.body.items.map((ticket: TicketResponse) => ({
          key: ticket.id,
          cells: [ticket.subject, ticket.customerEmail, ticket.status, ticket.category ?? 'Uncategorized', this.formatDate(ticket.updatedAt)]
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
    return Number.isNaN(date.valueOf()) ? '—' : new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' }).format(date);
  }
}
