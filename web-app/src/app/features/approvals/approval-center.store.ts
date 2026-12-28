import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiConfiguration } from '../../core/api/generated/api-configuration';
import { approvalsGet, ApprovalsGet$Params } from '../../core/api/generated/fn/triagent-api/approvals-get';
import { approvalsIdApprovePost } from '../../core/api/generated/fn/triagent-api/approvals-id-approve-post';
import { approvalsIdGet } from '../../core/api/generated/fn/triagent-api/approvals-id-get';
import { approvalsIdRejectPost } from '../../core/api/generated/fn/triagent-api/approvals-id-reject-post';
import { ApprovalDetailResponse } from '../../core/api/generated/models/approval-detail-response';
import { ApprovalResponse } from '../../core/api/generated/models/approval-response';
import { ExecutionRealtimeEvent, ExecutionRealtimeService } from '../../core/realtime/execution-realtime.service';

export type ApprovalStatusFilter = '' | 'Pending' | 'Approved' | 'Rejected' | 'Expired' | 'Superseded';

@Injectable({ providedIn: 'root' })
export class ApprovalCenterStore {
  private readonly http = inject(HttpClient);
  private readonly api = inject(ApiConfiguration);
  private readonly realtime = inject(ExecutionRealtimeService);

  readonly items = signal<ReadonlyArray<ApprovalResponse>>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly pageSize = signal(20);
  readonly status = signal<ApprovalStatusFilter>('Pending');
  readonly loading = signal(false);
  readonly error = signal(false);
  readonly selectedId = signal<string | null>(null);
  readonly detail = signal<ApprovalDetailResponse | null>(null);
  readonly detailLoading = signal(false);
  readonly detailError = signal(false);
  readonly deciding = signal(false);
  readonly liveAnnouncement = signal<string | null>(null);

  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize())));
  readonly hasPrevious = computed(() => this.page() > 1);
  readonly hasNext = computed(() => this.page() < this.totalPages());

  private active = false;

  constructor() {
    this.realtime.subscribe(event => this.handleEvent(event));
  }

  async load(page = this.page(), options: { silent?: boolean } = {}): Promise<void> {
    this.active = true;
    this.page.set(page);
    const requestedStatus = this.status();
    const requestedPage = page;
    if (!options.silent) this.loading.set(true);
    this.error.set(false);
    try {
      const params: ApprovalsGet$Params = { Page: requestedPage, PageSize: this.pageSize() };
      if (requestedStatus) params.status = requestedStatus;
      const { body } = await firstValueFrom(approvalsGet(this.http, this.api.rootUrl, params));
      if (!this.active || this.status() !== requestedStatus || this.page() !== requestedPage) return;
      this.items.set(body.items);
      this.total.set(Number(body.total));
    } catch {
      if (!options.silent && this.active && this.status() === requestedStatus && this.page() === requestedPage) this.error.set(true);
    } finally {
      if (this.active && this.status() === requestedStatus && this.page() === requestedPage) this.loading.set(false);
    }
  }

  async applyStatus(status: ApprovalStatusFilter): Promise<void> {
    this.status.set(status);
    await this.load(1);
  }

  async next(): Promise<void> {
    if (this.hasNext()) await this.load(this.page() + 1);
  }

  async previous(): Promise<void> {
    if (this.hasPrevious()) await this.load(this.page() - 1);
  }

  async open(id: string): Promise<void> {
    this.selectedId.set(id);
    this.detail.set(null);
    this.detailError.set(false);
    await this.loadDetail(id, false);
  }

  async refreshDetail(): Promise<void> {
    const id = this.selectedId();
    if (id) await this.loadDetail(id, true);
  }

  close(): void {
    this.selectedId.set(null);
    this.detail.set(null);
    this.detailError.set(false);
    this.detailLoading.set(false);
  }

  dispose(): void {
    this.active = false;
    this.close();
    this.items.set([]);
    this.total.set(0);
    this.page.set(1);
    this.status.set('Pending');
    this.loading.set(false);
    this.error.set(false);
    this.deciding.set(false);
    this.liveAnnouncement.set(null);
  }

  async approve(note?: string | null): Promise<boolean> {
    return this.decide('approve', note);
  }

  async reject(note: string): Promise<boolean> {
    return this.decide('reject', note);
  }

  private async decide(kind: 'approve' | 'reject', note?: string | null): Promise<boolean> {
    const id = this.selectedId();
    if (!id || this.deciding()) return false;
    this.deciding.set(true);
    try {
      const trimmed = note?.trim();
      const payload = { note: trimmed ? trimmed : null };
      const response = kind === 'approve'
        ? await firstValueFrom(approvalsIdApprovePost(this.http, this.api.rootUrl, { id, body: payload }))
        : await firstValueFrom(approvalsIdRejectPost(this.http, this.api.rootUrl, { id, body: payload }));
      const result = response.body;
      this.applyDecision(result);
      const toolName = this.detail()?.toolName ?? 'the requested action';
      this.liveAnnouncement.set(kind === 'approve' ? `Approval approved for ${toolName}.` : `Approval rejected for ${toolName}.`);
      void this.load(this.page(), { silent: true });
      if (this.selectedId() === result.id) void this.loadDetail(result.id, true);
      return true;
    } finally {
      this.deciding.set(false);
    }
  }

  private applyDecision(result: ApprovalResponse): void {
    this.items.update(list => list.map(item => item.id === result.id ? result : item));
    const current = this.detail();
    if (current && current.id === result.id) {
      this.detail.set({
        ...current,
        status: result.status,
        expired: result.expired,
        decidedByUserId: result.decidedByUserId,
        decidedAt: result.decidedAt,
        decisionNote: result.decisionNote,
      });
    }
  }

  private async loadDetail(id: string, keepExisting: boolean): Promise<void> {
    if (this.selectedId() !== id) return;
    const showSkeleton = !keepExisting || !this.detail();
    if (showSkeleton) this.detailLoading.set(true);
    this.detailError.set(false);
    try {
      const { body } = await firstValueFrom(approvalsIdGet(this.http, this.api.rootUrl, { id }));
      if (this.selectedId() === id) this.detail.set(body);
    } catch {
      if (this.selectedId() === id && showSkeleton) this.detailError.set(true);
    } finally {
      if (this.selectedId() === id) this.detailLoading.set(false);
    }
  }

  private handleEvent(event: ExecutionRealtimeEvent): void {
    if (!this.active) return;
    if (event.type === 'ApprovalRequested') {
      this.liveAnnouncement.set(`New approval requested for ${event.toolName || 'a tool action'}.`);
      if (this.status() === 'Pending' || this.status() === '') void this.load(1, { silent: true });
      if (this.selectedId() === event.approvalId) void this.loadDetail(event.approvalId, true);
      else if (this.selectedId() && this.detail()?.executionId === event.executionId) void this.loadDetail(this.selectedId()!, true);
      return;
    }

    const detail = this.detail();
    if (detail && detail.executionId === event.executionId) {
      this.detail.set({ ...detail, executionStatus: event.status, executionOutcome: event.outcome });
      this.liveAnnouncement.set(`Execution status changed to ${event.status} (${event.outcome}).`);
      void this.loadDetail(detail.id, true);
    }
    if (this.items().some(item => item.executionId === event.executionId)) void this.load(this.page(), { silent: true });
  }
}
