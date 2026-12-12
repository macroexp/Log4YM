import { describe, it, expect } from 'vitest';
import {
  createUdpIntegration,
  findPortConflicts,
  isReceiving,
  nextFreePort,
  normalizeUdpIntegration,
  uniqueName,
} from '../../utils/udpIntegrations';
import type { UdpIntegrationConfig } from '../../store/settingsStore';
import type { UdpIntegrationStatusEvent } from '../../api/signalr';

const integration = (overrides: Partial<UdpIntegrationConfig> = {}): UdpIntegrationConfig => ({
  id: 'x',
  type: 'Wsjtx',
  name: 'WSJT-X',
  enabled: true,
  listenPort: 2237,
  multicastEnabled: false,
  multicastAddress: '224.0.0.1',
  forwardTo: [],
  wsjtx: { logMode: 'AutoLog', followQsoInProgress: true },
  ...overrides,
});

describe('uniqueName', () => {
  it('uses the base name when free', () => {
    expect(uniqueName('WSJT-X', [])).toBe('WSJT-X');
  });

  it('numbers later copies, filling the first gap', () => {
    const existing = [integration({ name: 'WSJT-X' }), integration({ name: 'WSJT-X 3' })];
    expect(uniqueName('WSJT-X', existing)).toBe('WSJT-X 2');
  });
});

describe('nextFreePort', () => {
  it('returns the default port when unused', () => {
    expect(nextFreePort(2237, [])).toBe(2237);
  });

  it('skips ports used by any integration, enabled or not', () => {
    const existing = [integration({ listenPort: 2237 }), integration({ listenPort: 2238, enabled: false })];
    expect(nextFreePort(2237, existing)).toBe(2239);
  });
});

describe('createUdpIntegration', () => {
  it('creates a disabled WSJT-X integration with AutoLog', () => {
    const created = createUdpIntegration('Wsjtx', []);
    expect(created).toMatchObject({
      type: 'Wsjtx', name: 'WSJT-X', enabled: false, listenPort: 2237,
      multicastEnabled: false, multicastAddress: '224.0.0.1', forwardTo: [], wsjtx: { logMode: 'AutoLog', followQsoInProgress: true },
    });
    expect(created.id).toBeTruthy();
  });

  it('gives each integration a distinct id', () => {
    expect(createUdpIntegration('Wsjtx', []).id).not.toBe(createUdpIntegration('Wsjtx', []).id);
  });
});

describe('normalizeUdpIntegration', () => {
  it('fills missing fields with type defaults', () => {
    expect(normalizeUdpIntegration({ id: 'a', type: 'Wsjtx' })).toEqual({
      id: 'a', type: 'Wsjtx', name: 'WSJT-X', enabled: false, listenPort: 2237,
      multicastEnabled: false, multicastAddress: '224.0.0.1', forwardTo: [], wsjtx: { logMode: 'AutoLog', followQsoInProgress: true },
    });
  });

  it('turns follow on for integrations saved before the option existed', () => {
    const result = normalizeUdpIntegration({ id: 'a', type: 'Wsjtx', wsjtx: { logMode: 'Prefill' } as never });
    expect(result.wsjtx).toEqual({ logMode: 'Prefill', followQsoInProgress: true });
  });

  it('keeps saved values', () => {
    const saved = integration({ id: 'a', name: 'Rig 2', listenPort: 2240, forwardTo: ['127.0.0.1:2333'], wsjtx: { logMode: 'Prefill', followQsoInProgress: false } });
    expect(normalizeUdpIntegration(saved)).toEqual(saved);
  });

  it('treats null lists and options as defaults', () => {
    const result = normalizeUdpIntegration({ id: 'a', type: 'Wsjtx', forwardTo: null as unknown as string[], wsjtx: null });
    expect(result.forwardTo).toEqual([]);
    expect(result.wsjtx).toEqual({ logMode: 'AutoLog', followQsoInProgress: true });
  });

  it('assigns an id when missing', () => {
    expect(normalizeUdpIntegration({ type: 'Wsjtx' }).id).toBeTruthy();
  });
});

describe('findPortConflicts', () => {
  it('reports later enabled integrations on a taken port', () => {
    const list = [
      integration({ id: 'a', name: 'Rig 1', listenPort: 2237 }),
      integration({ id: 'b', name: 'Rig 2', listenPort: 2237 }),
      integration({ id: 'c', name: 'Rig 3', listenPort: 2238 }),
    ];
    expect(findPortConflicts(list)).toEqual({ b: 'Rig 1' });
  });

  it('ignores disabled integrations', () => {
    const list = [
      integration({ id: 'a', name: 'Off', listenPort: 2237, enabled: false }),
      integration({ id: 'b', name: 'On', listenPort: 2237 }),
    ];
    expect(findPortConflicts(list)).toEqual({});
  });
});

describe('isReceiving', () => {
  const status = (overrides: Partial<UdpIntegrationStatusEvent>): UdpIntegrationStatusEvent => ({
    integrationId: 'a', name: 'WSJT-X', type: 'Wsjtx', enabled: true, listening: true, port: 2237,
    multicast: false, errorMessage: null, clientId: 'WSJT-X', clientVersion: null,
    lastMessageUtc: null, lastLoggedCallsign: null, lastLogResult: null, ...overrides,
  });
  const now = Date.parse('2026-12-12T20:15:00Z');

  it('is true for a message in the last minute', () => {
    expect(isReceiving(status({ lastMessageUtc: '2026-12-12T20:14:30Z' }), now)).toBe(true);
  });

  it('is false when the last message is old', () => {
    expect(isReceiving(status({ lastMessageUtc: '2026-12-12T20:13:00Z' }), now)).toBe(false);
  });

  it('is false when not listening or nothing heard', () => {
    expect(isReceiving(status({ listening: false, lastMessageUtc: '2026-12-12T20:14:59Z' }), now)).toBe(false);
    expect(isReceiving(status({ clientId: null }), now)).toBe(false);
    expect(isReceiving(undefined, now)).toBe(false);
  });
});
