import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { auditEventsGet } from '../../core/api/generated/fn/triagent-api/audit-events-get';
import { executionsIdCancelPost } from '../../core/api/generated/fn/triagent-api/executions-id-cancel-post';
import { executionsIdGet } from '../../core/api/generated/fn/triagent-api/executions-id-get';
import { executionsIdRetryPost } from '../../core/api/generated/fn/triagent-api/executions-id-retry-post';
import { AuditEventRecord } from '../../core/api/generated/models/audit-event-record';
import { ExecutionDetailResponse } from '../../core/api/generated/models/execution-detail-response';
import { ExecutionRealtimeEvent, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';

export const terminalExecutionStatuses = ['Succeeded', 'Failed', 'Abstained', 'Cancelled'];

@Injectable({ providedIn: 'root' })
export class ExecutionDetailStore {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  private readonly realtime = inject(ExecutionRealtimeService);

  readonly detail = signal<ExecutionDetailResponse | null>(null);
  readonly audit = signal<ReadonlyArray<AuditEventRecord>>([]);
  readonly auditTotal = signal(0);
  readonly loading = signal(false);
  readonly error = signal(false);
  readonly auditLoading = signal(false);
  readonly auditError = signal(false);
  readonly busy = signal(false);
  readonly liveAnnouncement = signal<string | null>(null);

  private currentId: string | null = null;

  constructor() {
    this.realtime.subscribe(event => this.handleEvent(event));
  }

  async load(id: string): Promise<void> {
    this.currentId = id;
    this.loading.set(true);
    this.error.set(false);
    this.liveAnnouncement.set(null);
    try {
      const { body } = await firstValueFrom(executionsIdGet(this.http, this.api.rootUrl, { id }));
      if (this.currentId === id) {
        this.detail.set(body);
        void this.loadAudit(id);
      }
    } catch {
      if (this.currentId === id) {
        this.detail.set(null);
        this.audit.set([]);
        this.auditTotal.set(0);
        this.error.set(true);
      }
    } finally {
      if (this.currentId === id) this.loading.set(false);
    }
  }

  async refresh(): Promise<void> {
    const id = this.currentId;
    if (!id) return;
    try {
      const { body } = await firstValueFrom(executionsIdGet(this.http, this.api.rootUrl, { id }));
      if (this.currentId === id) this.detail.set(body);
    } catch {
      // Keep the last known snapshot; the user can reload after the connection recovers.
    }
  }

  async loadAudit(id = this.currentId ?? undefined): Promise<void> {
    if (!id) return;
    this.auditLoading.set(true);
    this.auditError.set(false);
    try {
      const { body } = await firstValueFrom(auditEventsGet(this.http, this.api.rootUrl, { ExecutionId: id, Page: 1, PageSize: 100 }));
      if (this.currentId === id) {
        this.audit.set(body.items);
        this.auditTotal.set(Number(body.total));
      }
    } catch {
      if (this.currentId === id) this.auditError.set(true);
    } finally {
      if (this.currentId === id) this.auditLoading.set(false);
    }
  }

  async cancel(): Promise<void> {
    const current = this.detail();
    if (!current || this.busy()) return;
    this.busy.set(true);
    try {
      const { body } = await firstValueFrom(executionsIdCancelPost(this.http, this.api.rootUrl, { id: current.id }));
      if (this.detail()?.id === current.id) {
        this.detail.set({ ...current, status: body.status, outcome: body.outcome, completedAt: body.completedAt, error: body.error });
      }
      this.liveAnnouncement.set(`Execution cancelled. Status ${body.status}.`);
      await this.refresh();
      await this.loadAudit(current.id);
    } finally {
      this.busy.set(false);
    }
  }

  async retry(): Promise<string | null> {
    const current = this.detail();
    if (!current || this.busy()) return null;
    this.busy.set(true);
    try {
      const { body } = await firstValueFrom(executionsIdRetryPost(this.http, this.api.rootUrl, { id: current.id }));
      return body.executionId;
    } finally {
      this.busy.set(false);
    }
  }

  clear(): void {
    this.currentId = null;
    this.detail.set(null);
    this.audit.set([]);
    this.auditTotal.set(0);
    this.error.set(false);
    this.loading.set(false);
    this.auditLoading.set(false);
    this.auditError.set(false);
    this.liveAnnouncement.set(null);
  }

  private handleEvent(event: ExecutionRealtimeEvent): void {
    const current = this.detail();
    if (!this.currentId || !current || event.executionId !== this.currentId) return;
    if (event.type === 'ExecutionUpdated') {
      this.detail.set({ ...current, status: event.status, outcome: event.outcome });
      this.liveAnnouncement.set(`Execution status changed to ${event.status} (${event.outcome}).`);
      void this.refresh();
      if (isTerminal(event.status)) void this.loadAudit(this.currentId);
    } else {
      this.liveAnnouncement.set(`Approval requested for ${event.toolName || 'a tool action'}.`);
      void this.refresh();
      void this.loadAudit(this.currentId);
    }
  }
}

export function isTerminal(status: string): boolean {
  return terminalExecutionStatuses.includes(status);
}
