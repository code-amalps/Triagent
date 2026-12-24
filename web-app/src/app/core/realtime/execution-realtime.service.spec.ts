import { TestBed } from '@angular/core/testing';
import { provideApiConfiguration } from '../api/generated/api-configuration';
import { AuthStore } from '../auth/auth.store';
import { EXECUTION_REALTIME_FACTORY, ExecutionRealtimeService, ExecutionRealtimeEvent } from './execution-realtime.service';
import { FakeRealtimeFactory } from './fake-realtime';

describe('ExecutionRealtimeService', () => {
  let service: ExecutionRealtimeService;
  let auth: AuthStore;
  let factory: FakeRealtimeFactory;

  beforeEach(() => {
    factory = new FakeRealtimeFactory();
    TestBed.configureTestingModule({
      providers: [provideApiConfiguration('/api'), { provide: EXECUTION_REALTIME_FACTORY, useValue: factory }],
    });
    service = TestBed.inject(ExecutionRealtimeService);
    auth = TestBed.inject(AuthStore);
  });

  it('does not connect without an in-memory access token', async () => {
    await service.connect();
    expect(factory.created).toHaveLength(0);
    expect(service.state()).toBe('disconnected');
  });

  it('connects to the hub with the token and forwards valid server events', async () => {
    auth.token.set('synthetic.jwt.value');
    const received: ExecutionRealtimeEvent[] = [];
    const unsubscribe = service.subscribe(event => received.push(event));

    await service.connect();

    expect(factory.created).toHaveLength(1);
    expect(factory.created[0].url).toBe('/hubs/executions');
    expect(factory.created[0].token).toBe('synthetic.jwt.value');
    expect(factory.connection.started).toBe(true);
    expect(service.state()).toBe('connected');

    factory.connection.emit('ExecutionUpdated', { executionId: 'exec-1', status: 'Running', outcome: 'None' });
    factory.connection.emit('ApprovalRequested', { approvalId: 'appr-1', executionId: 'exec-1', toolName: 'billing.issue_refund' });
    factory.connection.emit('ExecutionUpdated', { executionId: 'missing-status' });
    factory.connection.emit('ExecutionUpdated', null);

    expect(service.updates()).toEqual([{ type: 'ExecutionUpdated', executionId: 'exec-1', status: 'Running', outcome: 'None' }]);
    expect(service.approvals()).toEqual([{ type: 'ApprovalRequested', approvalId: 'appr-1', executionId: 'exec-1', toolName: 'billing.issue_refund' }]);
    expect(received).toHaveLength(2);

    unsubscribe();
    factory.connection.emit('ExecutionUpdated', { executionId: 'exec-2', status: 'Succeeded', outcome: 'Resolved' });
    expect(received).toHaveLength(2);

    await service.disconnect();
    expect(factory.connection.stopped).toBe(true);
    expect(service.state()).toBe('disconnected');
  });

  it('tracks reconnect state and resets when the connection closes', async () => {
    auth.token.set('token');
    await service.connect();
    factory.connection.simulateReconnecting();
    expect(service.state()).toBe('reconnecting');
    factory.connection.simulateReconnected();
    expect(service.state()).toBe('connected');
    factory.connection.simulateClosed();
    expect(service.state()).toBe('disconnected');

    await service.connect();
    expect(factory.created).toHaveLength(2);
  });

  it('stays disconnected and allows a retry when the hub start fails', async () => {
    auth.token.set('token');
    factory.connection.startError = new Error('offline');
    await service.connect();
    expect(service.state()).toBe('disconnected');
    expect(factory.connection.stopped).toBe(true);

    factory.connection.startError = null;
    await service.connect();
    expect(service.state()).toBe('connected');
    expect(factory.created).toHaveLength(2);
  });

  it('resolves the hub URL on the API origin when the API root is absolute', () => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [provideApiConfiguration('https://triagent.example.test/api'), { provide: EXECUTION_REALTIME_FACTORY, useValue: factory }],
    });
    expect(TestBed.inject(ExecutionRealtimeService).hubUrl()).toBe('https://triagent.example.test/hubs/executions');
  });
});
