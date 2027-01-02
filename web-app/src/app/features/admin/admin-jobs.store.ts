import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { adminJobsGet } from '../../core/api/generated/fn/triagent-api/admin-jobs-get';
import { adminJobsIdReplayPost } from '../../core/api/generated/fn/triagent-api/admin-jobs-id-replay-post';
import { AdminJobResponse } from '../../core/api/generated/models/admin-job-response';

export type JobStatusFilter = '' | 'Queued' | 'Running' | 'Succeeded' | 'Failed' | 'DeadLetter';

@Injectable({ providedIn: 'root' })
export class AdminJobsStore {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);

  readonly items = signal<ReadonlyArray<AdminJobResponse>>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly pageSize = signal(20);
  readonly status = signal<JobStatusFilter>('');
  readonly loading = signal(false);
  readonly error = signal(false);
  readonly replayingId = signal<string | null>(null);
  readonly replaying = computed(() => this.replayingId() !== null);
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / Math.max(1, this.pageSize()))));
  readonly hasPrevious = computed(() => this.page() > 1);
  readonly hasNext = computed(() => this.page() < this.totalPages());

  async load(page = this.page(), options: { silent?: boolean } = {}): Promise<void> {
    const targetPage = Math.max(1, page);
    const requestedStatus = this.status();
    if (!options.silent) this.loading.set(true);
    this.error.set(false);
    try {
      const { body } = await firstValueFrom(adminJobsGet(this.http, this.api.rootUrl, {
        status: requestedStatus || undefined,
        Page: targetPage,
        PageSize: this.pageSize(),
      }));
      this.items.set(body.items ?? []);
      this.total.set(Number(body.total));
      this.page.set(Number(body.page) || targetPage);
      this.pageSize.set(Number(body.pageSize) || this.pageSize());
    } catch {
      if (!options.silent) {
        this.items.set([]);
        this.error.set(true);
      }
    } finally {
      if (!options.silent) this.loading.set(false);
    }
  }

  async applyStatus(status: JobStatusFilter): Promise<void> {
    this.status.set(status);
    await this.load(1);
  }

  async previous(): Promise<void> {
    if (this.hasPrevious()) await this.load(this.page() - 1);
  }

  async next(): Promise<void> {
    if (this.hasNext()) await this.load(this.page() + 1);
  }

  async replay(id: string): Promise<AdminJobResponse> {
    if (this.replaying()) throw new Error('A replay is already in progress.');
    this.replayingId.set(id);
    try {
      const { body } = await firstValueFrom(adminJobsIdReplayPost(this.http, this.api.rootUrl, { id }));
      this.items.update(list => list.map(item => item.id === body.id ? body : item));
      await this.load(this.page(), { silent: true });
      return body;
    } finally {
      this.replayingId.set(null);
    }
  }
}
