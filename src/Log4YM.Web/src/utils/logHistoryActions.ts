import type { QsoResponse } from '../api/client';
import type { CallsignLookedUpEvent } from '../api/signalr';
import { gridToLatLon, calculateBearing, calculateDistance } from './maidenhead';

/**
 * Helpers behind the Log History row context menu.
 * Pure functions so they can be tested without the grid.
 */

/** QRZ.com page for a callsign. */
export function qrzUrl(callsign: string): string {
  return `https://www.qrz.com/db/${encodeURIComponent(callsign.trim().toUpperCase())}`;
}

function isFiniteNumber(v: unknown): v is number {
  return typeof v === 'number' && Number.isFinite(v);
}

/**
 * Where a logged QSO's station was. Prefers the stored station coordinates
 * (set by the completion step), then the QSO's own grid, then the station's grid.
 */
export function qsoLocation(qso: QsoResponse): { lat: number; lon: number } | null {
  const lat = qso.station?.latitude;
  const lon = qso.station?.longitude;
  if (isFiniteNumber(lat) && isFiniteNumber(lon)) return { lat, lon };

  for (const grid of [qso.grid, qso.station?.grid]) {
    if (!grid) continue;
    // gridToLatLon takes 4 or 6 characters; trim longer locators to 6
    const coords = gridToLatLon(grid.trim().slice(0, 6));
    if (coords) return coords;
  }
  return null;
}

/**
 * A map target for a logged QSO, in the same shape the Map and Globe use for a
 * looked-up callsign. Null when the QSO has no usable location.
 */
export function qsoToMapTarget(
  qso: QsoResponse,
  home?: { lat: number; lon: number } | null,
): CallsignLookedUpEvent | null {
  const loc = qsoLocation(qso);
  if (!loc) return null;

  const target: CallsignLookedUpEvent = {
    callsign: qso.callsign,
    name: qso.station?.name || qso.name || undefined,
    grid: qso.grid || qso.station?.grid || undefined,
    latitude: loc.lat,
    longitude: loc.lon,
    country: qso.station?.country || qso.country || undefined,
    dxcc: qso.station?.dxcc,
    state: qso.station?.state,
  };

  if (home && isFiniteNumber(home.lat) && isFiniteNumber(home.lon)) {
    target.bearing = calculateBearing(home.lat, home.lon, loc.lat, loc.lon);
    target.distance = calculateDistance(home.lat, home.lon, loc.lat, loc.lon);
  }
  return target;
}

/**
 * Home station coordinates, in the same order the Map and Globe use:
 * explicit lat/lon in settings, then the settings grid, then the legacy station grid.
 */
export function homeCoords(
  station: { latitude: number | null; longitude: number | null; gridSquare: string },
  legacyGrid?: string | null,
): { lat: number; lon: number } | null {
  if (station.latitude != null && station.longitude != null) {
    return { lat: station.latitude, lon: station.longitude };
  }
  if (station.gridSquare) {
    const coords = gridToLatLon(station.gridSquare);
    if (coords) return coords;
  }
  return legacyGrid ? gridToLatLon(legacyGrid) : null;
}

/** A stored QSO frequency (kHz) in MHz, or null when there is none. */
export function qsoFrequencyMhz(frequencyKhz: number | undefined | null): number | null {
  if (frequencyKhz == null || !Number.isFinite(frequencyKhz) || frequencyKhz <= 0) return null;
  return frequencyKhz / 1000;
}

/** A stored frequency (kHz) as the text of an MHz input: 14075.5 → "14.0755". */
export function khzToMhzInput(frequencyKhz: number | undefined | null): string {
  const mhz = qsoFrequencyMhz(frequencyKhz);
  return mhz == null ? '' : String(Number(mhz.toFixed(6)));
}

/** An MHz input back to kHz for storage, to 1 Hz: "14.0755" → 14075.5. Undefined when blank or invalid. */
export function mhzInputToKhz(text: string): number | undefined {
  const mhz = parseFloat(text);
  if (!Number.isFinite(mhz) || mhz <= 0) return undefined;
  return Math.round(mhz * 1_000_000) / 1000;
}

/** MHz to Hz precision, trailing zeros trimmed but at least 3 decimals: 14.0755 → "14.0755 MHz". */
export function formatMhz(mhz: number): string {
  let text = mhz.toFixed(6);
  while (text.endsWith('0') && text.split('.')[1].length > 3) text = text.slice(0, -1);
  return `${text} MHz`;
}

/** "HHMM" or "HHMMSS" → "HH:MM" or "HH:MM:SS". */
export function formatQsoTime(time?: string): string {
  if (!time) return '';
  const t = time.replace(/:/g, '');
  if (!/^\d{4}(\d{2})?$/.test(t)) return time;
  return t.length === 6 ? `${t.slice(0, 2)}:${t.slice(2, 4)}:${t.slice(4, 6)}` : `${t.slice(0, 2)}:${t.slice(2, 4)}`;
}

/** QSO date as YYYY-MM-DD in UTC, the way the log stores it. */
export function formatQsoDateUtc(date: string): string {
  const d = new Date(date);
  if (Number.isNaN(d.getTime())) return date;
  return d.toISOString().slice(0, 10);
}

/** Keep a menu of the given size inside the viewport. */
export function clampMenuPosition(
  x: number,
  y: number,
  menu: { width: number; height: number },
  viewport: { width: number; height: number },
  margin = 4,
): { x: number; y: number } {
  const maxX = viewport.width - menu.width - margin;
  const maxY = viewport.height - menu.height - margin;
  return {
    x: Math.max(margin, Math.min(x, maxX)),
    y: Math.max(margin, Math.min(y, maxY)),
  };
}
