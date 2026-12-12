import { describe, it, expect } from 'vitest';
import { wsjtxQsoToLogEntry, wsjtxInProgressToLogEntry, wsjtxSourceLabel, withCurrentOption } from '../../utils/wsjtxPrefill';
import type { WsjtxQsoPrefillEvent, WsjtxQsoInProgressEvent } from '../../api/signalr';

const evt = (overrides: Partial<WsjtxQsoPrefillEvent> = {}): WsjtxQsoPrefillEvent => ({
  integrationName: 'WSJT-X',
  sourceId: 'WSJT-X',
  callsign: 'K1ABC',
  qsoDate: '2026-12-12T20:15:00Z',
  timeOn: '201500',
  band: '20m',
  mode: 'FT8',
  frequency: 14075.123,
  rstSent: '-10',
  rstRcvd: '-12',
  name: null,
  grid: 'FN42',
  comment: null,
  ...overrides,
});

describe('wsjtxQsoToLogEntry', () => {
  it('maps a WSJT-X QSO onto the Log Entry fields', () => {
    expect(wsjtxQsoToLogEntry(evt())).toEqual({
      callsign: 'K1ABC',
      band: '20m',
      mode: 'FT8',
      frequency: '14075.123',
      rstSent: '-10',
      rstRcvd: '-12',
      name: '',
      grid: 'FN42',
      comment: '',
      qsoDate: '2026-12-12',
      qsoTime: '20:15',
    });
  });

  it('normalises case of callsign, band, mode and grid', () => {
    const result = wsjtxQsoToLogEntry(evt({ callsign: 'k1abc', band: '20M', mode: 'ft4', grid: 'fn42ab' }));
    expect(result.callsign).toBe('K1ABC');
    expect(result.band).toBe('20m');
    expect(result.mode).toBe('FT4');
    expect(result.grid).toBe('FN42AB');
  });

  it('accepts four-digit ADIF times', () => {
    expect(wsjtxQsoToLogEntry(evt({ timeOn: '0705' })).qsoTime).toBe('07:05');
  });

  it('falls back to the QSO date-time when TIME_ON is missing', () => {
    expect(wsjtxQsoToLogEntry(evt({ timeOn: '', qsoDate: '2026-12-12T03:04:59Z' })).qsoTime).toBe('03:04');
  });

  it('uses the UTC date even near midnight', () => {
    const result = wsjtxQsoToLogEntry(evt({ qsoDate: '2026-12-12T23:59:00Z', timeOn: '235900' }));
    expect(result.qsoDate).toBe('2026-12-12');
    expect(result.qsoTime).toBe('23:59');
  });

  it('leaves frequency and reports empty when WSJT-X sent none', () => {
    const result = wsjtxQsoToLogEntry(evt({ frequency: null, rstSent: null, rstRcvd: null }));
    expect(result.frequency).toBe('');
    expect(result.rstSent).toBe('');
    expect(result.rstRcvd).toBe('');
  });

  it('keeps name and comment', () => {
    const result = wsjtxQsoToLogEntry(evt({ name: 'Bob', comment: 'tnx QSO' }));
    expect(result.name).toBe('Bob');
    expect(result.comment).toBe('tnx QSO');
  });
});

describe('withCurrentOption', () => {
  it('returns the list unchanged when the value is already in it', () => {
    const modes = ['SSB', 'FT8'];
    expect(withCurrentOption(modes, 'FT8')).toBe(modes);
  });

  it('appends a value that is not in the list', () => {
    expect(withCurrentOption(['SSB', 'FT8'], 'Q65')).toEqual(['SSB', 'FT8', 'Q65']);
  });

  it('does not append an empty value', () => {
    expect(withCurrentOption(['SSB'], '')).toEqual(['SSB']);
  });
});

describe('wsjtxInProgressToLogEntry', () => {
  const live = (overrides: Partial<WsjtxQsoInProgressEvent> = {}): WsjtxQsoInProgressEvent => ({
    integrationName: 'WSJT-X', sourceId: 'JTDX', dxCall: 'k1abc', dxGrid: 'fn42', band: '20M',
    frequency: 14075.5, mode: 'ft8', reportSent: '-07', transmitting: false, ...overrides,
  });

  it('maps the in-progress QSO onto the Log Entry fields', () => {
    expect(wsjtxInProgressToLogEntry(live())).toEqual({
      callsign: 'K1ABC', band: '20m', mode: 'FT8', frequency: '14075.500', grid: 'FN42', rstSent: '-07', rstRcvd: '',
    });
  });

  it('includes the received report once decoded', () => {
    expect(wsjtxInProgressToLogEntry(live({ reportReceived: '-12' })).rstRcvd).toBe('-12');
  });

  it('leaves missing values empty', () => {
    expect(wsjtxInProgressToLogEntry(live({ dxGrid: null, mode: null, reportSent: null, frequency: 0, band: '' })))
      .toEqual({ callsign: 'K1ABC', band: '', mode: '', frequency: '', grid: '', rstSent: '', rstRcvd: '' });
  });
});

describe('wsjtxSourceLabel', () => {
  it('shows program and integration when they differ', () => {
    expect(wsjtxSourceLabel('JTDX', 'Rig 2')).toBe('JTDX (Rig 2)');
  });

  it('shows the name once when they match', () => {
    expect(wsjtxSourceLabel('WSJT-X', 'WSJT-X')).toBe('WSJT-X');
  });

  it('falls back sensibly', () => {
    expect(wsjtxSourceLabel('', 'Rig 2')).toBe('Rig 2');
    expect(wsjtxSourceLabel(null, null)).toBe('WSJT-X');
  });
});
