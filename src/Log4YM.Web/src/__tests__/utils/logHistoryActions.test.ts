import { describe, it, expect } from 'vitest';
import type { QsoResponse } from '../../api/client';
import {
  clampMenuPosition,
  formatQsoDateUtc,
  formatMhz,
  khzToMhzInput,
  mhzInputToKhz,
  formatQsoTime,
  homeCoords,
  qrzUrl,
  qsoFrequencyMhz,
  qsoLocation,
  qsoToMapTarget,
} from '../../utils/logHistoryActions';

const qso = (overrides: Partial<QsoResponse> = {}): QsoResponse => ({
  id: 'q1',
  callsign: 'EI6LF',
  qsoDate: '2026-12-12T00:00:00Z',
  timeOn: '2015',
  band: '20m',
  mode: 'FT8',
  createdAt: '2026-12-12T20:16:00Z',
  ...overrides,
});

describe('qrzUrl', () => {
  it('uppercases and encodes the callsign', () => {
    expect(qrzUrl('ei6lf')).toBe('https://www.qrz.com/db/EI6LF');
    expect(qrzUrl(' ea8/w1aw ')).toBe('https://www.qrz.com/db/EA8%2FW1AW');
  });
});

describe('qsoLocation', () => {
  it('prefers stored station coordinates', () => {
    const loc = qsoLocation(qso({ grid: 'IO63', station: { latitude: 52.25, longitude: -7.11, grid: 'IO62' } }));
    expect(loc).toEqual({ lat: 52.25, lon: -7.11 });
  });

  it('falls back to the QSO grid, then the station grid', () => {
    expect(qsoLocation(qso({ grid: 'IO63' }))).toEqual({ lat: 53.5, lon: -7 });
    expect(qsoLocation(qso({ station: { grid: 'IO63' } }))).toEqual({ lat: 53.5, lon: -7 });
  });

  it('trims 8-character locators to 6', () => {
    expect(qsoLocation(qso({ grid: 'FN31pr45' }))).not.toBeNull();
  });

  it('returns null with no usable location', () => {
    expect(qsoLocation(qso())).toBeNull();
    expect(qsoLocation(qso({ grid: 'ZZ99' }))).toBeNull();
    expect(qsoLocation(qso({ station: { latitude: Number.NaN, longitude: 1 } }))).toBeNull();
  });
});

describe('qsoToMapTarget', () => {
  it('builds a target with bearing and distance from home', () => {
    const target = qsoToMapTarget(
      qso({ grid: 'IO63', name: 'Brian', station: { country: 'Ireland', dxcc: 245 } }),
      { lat: 42.5, lon: -83.5 }, // Detroit area
    );
    expect(target).toMatchObject({
      callsign: 'EI6LF', name: 'Brian', grid: 'IO63', latitude: 53.5, longitude: -7,
      country: 'Ireland', dxcc: 245,
    });
    expect(target!.bearing).toBeGreaterThan(40);
    expect(target!.bearing).toBeLessThan(60);
    expect(target!.distance).toBeGreaterThan(5000);
    expect(target!.distance).toBeLessThan(6000);
  });

  it('omits bearing and distance without a home location', () => {
    const target = qsoToMapTarget(qso({ grid: 'IO63' }));
    expect(target?.bearing).toBeUndefined();
    expect(target?.distance).toBeUndefined();
  });

  it('returns null when the QSO has no location', () => {
    expect(qsoToMapTarget(qso(), { lat: 0, lon: 0 })).toBeNull();
  });
});

describe('homeCoords', () => {
  it('uses explicit coordinates, then the settings grid, then the legacy grid', () => {
    expect(homeCoords({ latitude: 1, longitude: 2, gridSquare: 'IO63' }, 'FN31')).toEqual({ lat: 1, lon: 2 });
    expect(homeCoords({ latitude: null, longitude: null, gridSquare: 'IO63' }, 'FN31')).toEqual({ lat: 53.5, lon: -7 });
    expect(homeCoords({ latitude: null, longitude: null, gridSquare: '' }, 'IO63')).toEqual({ lat: 53.5, lon: -7 });
    expect(homeCoords({ latitude: null, longitude: null, gridSquare: '' }, null)).toBeNull();
  });
});

describe('frequency units', () => {
  it('reads stored kHz as MHz', () => {
    expect(qsoFrequencyMhz(14074)).toBeCloseTo(14.074);
    expect(qsoFrequencyMhz(136)).toBeCloseTo(0.136);
    expect(qsoFrequencyMhz(undefined)).toBeNull();
    expect(qsoFrequencyMhz(0)).toBeNull();
    expect(qsoFrequencyMhz(Number.NaN)).toBeNull();
  });

  it('round-trips the edit form without float noise', () => {
    expect(khzToMhzInput(14075.5)).toBe('14.0755');
    expect(khzToMhzInput(14074)).toBe('14.074');
    expect(khzToMhzInput(144174.123)).toBe('144.174123');
    expect(khzToMhzInput(undefined)).toBe('');
    expect(mhzInputToKhz('14.0755')).toBe(14075.5);
    expect(mhzInputToKhz('14.074')).toBe(14074);
    expect(mhzInputToKhz('0.1375')).toBe(137.5);
    expect(mhzInputToKhz('')).toBeUndefined();
    expect(mhzInputToKhz('abc')).toBeUndefined();
    expect(mhzInputToKhz(khzToMhzInput(7074.0))).toBe(7074);
  });
});

describe('formatting', () => {
  it('formats MHz to Hz precision with at least 3 decimals', () => {
    expect(formatMhz(14.0755)).toBe('14.0755 MHz');
    expect(formatMhz(14.074)).toBe('14.074 MHz');
    expect(formatMhz(7)).toBe('7.000 MHz');
    expect(formatMhz(14.075512)).toBe('14.075512 MHz');
    expect(formatMhz(0.1375)).toBe('0.1375 MHz');
  });

  it('formats ADIF times', () => {
    expect(formatQsoTime('2015')).toBe('20:15');
    expect(formatQsoTime('201530')).toBe('20:15:30');
    expect(formatQsoTime('20:15')).toBe('20:15');
    expect(formatQsoTime(undefined)).toBe('');
  });

  it('formats the QSO date in UTC whatever the local zone', () => {
    expect(formatQsoDateUtc('2026-12-12T00:00:00Z')).toBe('2026-12-12');
    expect(formatQsoDateUtc('not a date')).toBe('not a date');
  });
});

describe('clampMenuPosition', () => {
  const viewport = { width: 1000, height: 800 };
  const menu = { width: 200, height: 300 };

  it('leaves a menu that fits where it was opened', () => {
    expect(clampMenuPosition(100, 100, menu, viewport)).toEqual({ x: 100, y: 100 });
  });

  it('pulls a menu back inside the right and bottom edges', () => {
    expect(clampMenuPosition(950, 700, menu, viewport)).toEqual({ x: 796, y: 496 });
  });
});
