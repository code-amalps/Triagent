import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { executionsGet } from '../../core/api/generated/fn/triagent-api/executions-get';
import { ExecutionResponse } from '../../core/api/generated/models/execution-response';
import { ExecutionRealtimeEvent, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';

export interface ExecutionListFilters {
  readonly status: string;
  readonly outcome: string;
}

@Injectable({ providedIn: 'root' })
export class ExecutionListStore {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  private readonly realtime = inject(ExecutionRealtimeService);

  readonly items = signal<ReadonlyArray<ExecutionResponse>>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly pageSize = signal(20);
  readonly loading = signal(false);
  readonly error = signal(false);
  readonly filters = signal<ExecutionListFilters>({ status: '', outcome: '' });
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / Math.max(1, this.pageSize()))));
  readonly hasPrevious = computed(() => this.page() > 1);
  readonly hasNext = computed(() => this.page() < this.totalPages());

  constructor() {
    this.realtime.subscribe(event => this.handleEvent(event));
  }

  async load(page = this.page()): Promise<void> {
    const targetPage = Math.max(1, page);
    this.loading.set(true);
    this.error.set(false);
    try {
      const filters = this.filters();
      const { body } = await firstValueFrom(executionsGet(this.http, this.api.rootUrl, {
        status: filters.status || undefined,
        outcome: filters.outcome || undefined,
        Page: targetPage,
        PageSize: this.pageSize(),
      }));
      this.items.set(body.items);
      this.total.set(Number(body.total));
      this.page.set(Number(body.page) || targetPage);
      this.pageSize.set(Number(body.pageSize) || this.pageSize());
    } catch {
      this.items.set([]);
      this.error.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  async applyFilters(filters: Partial<ExecutionListFilters>): Promise<void> {
    this.filters.update(current => ({ ...current, ...filters }));
    await this.load(1);
  }

  async previous(): Promise<void> {
    if (this.hasPrevious()) await this.load(this.page() - 1);
  }

  async next(): Promise<void> {
    if (this.hasNext()) await this.load(this.page() + 1);
  }

  private handleEvent(event: ExecutionRealtimeEvent): void {
    if (event.type !== 'ExecutionUpdated') return;
    const items = this.items();
    let changed = false;
    const updated = items.map(item => {
      if (item.id !== event.executionId) return item;
      changed = true;
      return { ...item, status: event.status, outcome: event.outcome };
    });
    if (changed) this.items.set(updated);
  }
}
