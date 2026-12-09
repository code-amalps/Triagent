import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Profile } from './api.models';
import { SessionService } from './session.service';

const store = new Map<string, string>();

vi.stubGlobal('localStorage', {
  getItem: (key: string) => store.get(key) ?? null,
  setItem: (key: string, value: string) => store.set(key, value),
  removeItem: (key: string) => store.delete(key),
});

function profile(overrides: Partial<Profile> = {}): Profile {
  return {
    keyId: '01JKEY',
    keyPrefix: 'tg_admin_ab',
    role: 'admin',
    tenantId: '01JTENANT',
    teamId: null,
    defaultApp: 'support',
    allowLogging: true,
    lastUsedAt: null,
    ...overrides,
  };
}

describe('SessionService', () => {
  beforeEach(() => {
    store.clear();
    TestBed.configureTestingModule({});
  });

  it('persists the trimmed key and clears it on sign out', () => {
    const session = TestBed.inject(SessionService);

    session.setKey('  tg_admin_example  ');

    expect(session.adminKey()).toBe('tg_admin_example');
    expect(session.hasKey()).toBe(true);
    expect(store.get('tg.adminKey')).toBe('tg_admin_example');

    session.clear();

    expect(session.adminKey()).toBe('');
    expect(session.hasKey()).toBe(false);
    expect(store.has('tg.adminKey')).toBe(false);
  });

  it('treats admin keys as mutable and viewer keys as read-only', () => {
    const session = TestBed.inject(SessionService);

    session.setKey('tg_admin_example');
    session.setProfile(profile());
    expect(session.role()).toBe('admin');
    expect(session.canMutate()).toBe(true);

    session.setProfile(profile({ role: 'viewer', keyPrefix: 'tg_view_example' }));
    expect(session.role()).toBe('viewer');
    expect(session.canMutate()).toBe(false);
  });

  it('forgets the profile whenever the key changes', () => {
    const session = TestBed.inject(SessionService);

    session.setKey('tg_admin_example');
    session.setProfile(profile());
    session.setKey('tg_viewer_example');

    expect(session.profile()).toBeNull();
    expect(session.canMutate()).toBe(false);
  });
});
