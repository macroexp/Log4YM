import type { UdpIntegrationConfig, UdpIntegrationType, WsjtxOptions } from '../store/settingsStore';
import type { UdpIntegrationStatusEvent } from '../api/signalr';

/** Static facts about each integration type. The UI pieces live in components/udp/registry. */
export interface UdpIntegrationTypeInfo {
  label: string;
  defaultName: string;
  defaultPort: number;
  description: string;
}

export const UDP_INTEGRATION_TYPES: Record<UdpIntegrationType, UdpIntegrationTypeInfo> = {
  Wsjtx: {
    label: 'WSJT-X / JTDX / MSHV',
    defaultName: 'WSJT-X',
    defaultPort: 2237,
    description: 'Log QSOs from digital-mode programs that speak the WSJT-X UDP protocol.',
  },
};

export const DEFAULT_MULTICAST_ADDRESS = '224.0.0.1';
const DEFAULT_WSJTX_OPTIONS: WsjtxOptions = { logMode: 'AutoLog', followQsoInProgress: true };

function newId(): string {
  return globalThis.crypto?.randomUUID?.().replace(/-/g, '') ?? Math.random().toString(36).slice(2);
}

/** "WSJT-X", then "WSJT-X 2", "WSJT-X 3", ... */
export function uniqueName(base: string, existing: UdpIntegrationConfig[]): string {
  const names = new Set(existing.map((i) => i.name));
  if (!names.has(base)) return base;
  for (let n = 2; ; n++) {
    if (!names.has(`${base} ${n}`)) return `${base} ${n}`;
  }
}

/** The type's default port, or the next one up that no other integration uses. */
export function nextFreePort(start: number, existing: UdpIntegrationConfig[]): number {
  const used = new Set(existing.map((i) => i.listenPort));
  let port = start;
  while (used.has(port) && port < 65535) port++;
  return port;
}

export function createUdpIntegration(type: UdpIntegrationType, existing: UdpIntegrationConfig[]): UdpIntegrationConfig {
  const info = UDP_INTEGRATION_TYPES[type];
  return {
    id: newId(),
    type,
    name: uniqueName(info.defaultName, existing),
    enabled: false,
    listenPort: nextFreePort(info.defaultPort, existing),
    multicastEnabled: false,
    multicastAddress: DEFAULT_MULTICAST_ADDRESS,
    forwardTo: [],
    wsjtx: type === 'Wsjtx' ? { ...DEFAULT_WSJTX_OPTIONS } : null,
  };
}

/** Fill in anything missing from a saved integration (older or hand-edited settings). */
export function normalizeUdpIntegration(raw: Partial<UdpIntegrationConfig>): UdpIntegrationConfig {
  const type: UdpIntegrationType = raw.type && raw.type in UDP_INTEGRATION_TYPES ? raw.type : 'Wsjtx';
  const info = UDP_INTEGRATION_TYPES[type];
  return {
    id: raw.id || newId(),
    type,
    name: raw.name || info.defaultName,
    enabled: raw.enabled ?? false,
    listenPort: raw.listenPort ?? info.defaultPort,
    multicastEnabled: raw.multicastEnabled ?? false,
    multicastAddress: raw.multicastAddress || DEFAULT_MULTICAST_ADDRESS,
    forwardTo: raw.forwardTo ?? [],
    wsjtx: type === 'Wsjtx' ? { ...DEFAULT_WSJTX_OPTIONS, ...raw.wsjtx } : raw.wsjtx ?? null,
  };
}

/**
 * Enabled integrations that share a port with an earlier enabled one, mapped to the name of
 * the integration that has the port. Mirrors the server, which only starts the first.
 */
export function findPortConflicts(integrations: UdpIntegrationConfig[]): Record<string, string> {
  const owners = new Map<number, string>();
  const conflicts: Record<string, string> = {};
  for (const i of integrations) {
    if (!i.enabled) continue;
    const owner = owners.get(i.listenPort);
    if (owner !== undefined) conflicts[i.id] = owner;
    else owners.set(i.listenPort, i.name);
  }
  return conflicts;
}

/** Whole seconds since an ISO timestamp, or null if there is none. */
export function secondsAgo(iso: string | null, now: number): number | null {
  if (!iso) return null;
  const t = new Date(iso).getTime();
  return Number.isNaN(t) ? null : Math.max(0, Math.round((now - t) / 1000));
}

/** True when the integration has heard from its program in the last minute. */
export function isReceiving(status: UdpIntegrationStatusEvent | undefined, now = Date.now()): boolean {
  if (!status?.listening || !status.clientId) return false;
  const ago = secondsAgo(status.lastMessageUtc, now);
  return ago != null && ago < 60;
}
