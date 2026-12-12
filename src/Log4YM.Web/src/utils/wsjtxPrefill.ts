import type { WsjtxQsoInProgressEvent, WsjtxQsoPrefillEvent } from '../api/signalr';

/** Values for the Log Entry form, in the formats its inputs use. */
export interface LogEntryPrefill {
  callsign: string;
  band: string;
  mode: string;
  frequency: string;  // kHz, 3 decimals
  rstSent: string;
  rstRcvd: string;
  name: string;
  grid: string;
  comment: string;
  qsoDate: string;    // YYYY-MM-DD (UTC)
  qsoTime: string;    // HH:MM (UTC)
}

/**
 * ADIF TIME_ON is HHMM or HHMMSS; the form's time input wants HH:MM.
 * Falls back to the time part of the full QSO date-time.
 */
function toFormTime(timeOn: string | null | undefined, isoDate: Date): string {
  const digits = (timeOn ?? '').replace(/\D/g, '');
  if (digits.length >= 4) {
    return `${digits.slice(0, 2)}:${digits.slice(2, 4)}`;
  }
  return isoDate.toISOString().slice(11, 16);
}

export function wsjtxQsoToLogEntry(evt: WsjtxQsoPrefillEvent): LogEntryPrefill {
  const date = new Date(evt.qsoDate);
  const validDate = !Number.isNaN(date.getTime()) ? date : new Date();

  return {
    callsign: (evt.callsign ?? '').toUpperCase(),
    band: (evt.band ?? '').toLowerCase(),
    mode: (evt.mode ?? '').toUpperCase(),
    frequency: evt.frequency != null ? evt.frequency.toFixed(3) : '',
    rstSent: evt.rstSent ?? '',
    rstRcvd: evt.rstRcvd ?? '',
    name: evt.name ?? '',
    grid: (evt.grid ?? '').toUpperCase(),
    comment: evt.comment ?? '',
    qsoDate: validDate.toISOString().slice(0, 10),
    qsoTime: toFormTime(evt.timeOn, validDate),
  };
}

/**
 * Option list for a <select> that must also show a value not in the standard list
 * (e.g. Q65 or JT65 from WSJT-X), so the form never silently shows a different value.
 */
export function withCurrentOption(options: string[], current: string): string[] {
  return current && !options.includes(current) ? [...options, current] : options;
}

/** Fields known while a QSO is still in progress. Name, comment and time are left alone. */
export interface LogEntryInProgress {
  callsign: string;
  band: string;
  mode: string;
  frequency: string;  // kHz, 3 decimals
  grid: string;
  rstSent: string;
  rstRcvd: string;  // empty until the other station's report has been decoded
}

export function wsjtxInProgressToLogEntry(evt: WsjtxQsoInProgressEvent): LogEntryInProgress {
  return {
    callsign: (evt.dxCall ?? '').toUpperCase(),
    band: (evt.band ?? '').toLowerCase(),
    mode: (evt.mode ?? '').toUpperCase(),
    frequency: evt.frequency ? evt.frequency.toFixed(3) : '',
    grid: (evt.dxGrid ?? '').toUpperCase(),
    rstSent: evt.reportSent ?? '',
    rstRcvd: evt.reportReceived ?? '',
  };
}

/** Banner label for a QSO from WSJT-X: "JTDX (Rig 2)", or just the name when they match. */
export function wsjtxSourceLabel(sourceId: string | null | undefined, integrationName: string | null | undefined): string {
  if (integrationName && sourceId && integrationName !== sourceId) return `${sourceId} (${integrationName})`;
  return sourceId || integrationName || 'WSJT-X';
}
