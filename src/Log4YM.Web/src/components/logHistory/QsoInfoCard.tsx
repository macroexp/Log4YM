import { useEffect, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { ExternalLink, MapPin, Pencil, X } from 'lucide-react';
import type { QsoResponse } from '../../api/client';
import { getCountryFlag } from '../../core/countryFlags';
import { formatMhz, formatQsoDateUtc, formatQsoTime, qsoFrequencyMhz } from '../../utils/logHistoryActions';

export interface QsoInfoCardProps {
  qso: QsoResponse;
  /** Bearing and distance from home, when both locations are known */
  bearing?: number;
  distanceKm?: number;
  canShowOnMap: boolean;
  onShowOnMap: () => void;
  onOpenQrz: () => void;
  onEdit: () => void;
  onClose: () => void;
}

function Field({ label, children, mono }: { label: string; children: ReactNode; mono?: boolean }) {
  return (
    <div className="min-w-0">
      <dt className="text-[10px] uppercase tracking-wider text-dark-300 font-ui">{label}</dt>
      <dd className={`text-sm text-dark-200 truncate ${mono ? 'font-mono' : 'font-ui'}`}>{children}</dd>
    </div>
  );
}

/** Read-only card with everything the log holds for one QSO. */
export function QsoInfoCard({
  qso, bearing, distanceKm, canShowOnMap, onShowOnMap, onOpenQrz, onEdit, onClose,
}: QsoInfoCardProps) {
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const name = qso.station?.name || qso.name;
  const country = qso.station?.country || qso.country;
  const grid = qso.grid || qso.station?.grid;
  const mhz = qsoFrequencyMhz(qso.frequency);
  const timeOn = formatQsoTime(qso.timeOn);
  const timeOff = formatQsoTime(qso.timeOff);
  const place = [qso.station?.state, country].filter(Boolean).join(', ');

  return createPortal(
    <div
      className="fixed inset-0 bg-black/60 flex items-center justify-center z-50"
      onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label={`QSO with ${qso.callsign}`}
        className="bg-dark-800 rounded-lg max-w-lg w-full mx-4 border border-glass-200 shadow-xl"
      >
        {/* Header: who */}
        <div className="flex items-start gap-3 p-5 pb-4 border-b border-glass-100">
          <span className="text-4xl leading-none" title={country}>{getCountryFlag(country, '🏳️')}</span>
          <div className="flex-1 min-w-0">
            <p className="text-2xl font-mono font-bold text-accent-primary">{qso.callsign}</p>
            <p className="text-sm text-dark-200 font-ui truncate">{name || 'No name on file'}</p>
            {place && <p className="text-xs text-dark-300 font-ui truncate">{place}</p>}
          </div>
          <button type="button" onClick={onClose} aria-label="Close" className="text-dark-300 hover:text-dark-200">
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Body: the contact */}
        <dl className="grid grid-cols-3 gap-x-4 gap-y-3 p-5">
          <Field label="Date (UTC)" mono>{formatQsoDateUtc(qso.qsoDate)}</Field>
          <Field label="Time (UTC)" mono>{timeOff && timeOff !== timeOn ? `${timeOn}–${timeOff}` : timeOn}</Field>
          <Field label="Band / Mode" mono>{qso.band} · {qso.mode}</Field>
          <Field label="Frequency" mono>{mhz != null ? formatMhz(mhz) : '—'}</Field>
          <Field label="RST sent" mono>{qso.rstSent || '—'}</Field>
          <Field label="RST rcvd" mono>{qso.rstRcvd || '—'}</Field>
          <Field label="Grid" mono>{grid || '—'}</Field>
          <Field label="Bearing" mono>{bearing != null ? `${Math.round(bearing)}°` : '—'}</Field>
          <Field label="Distance" mono>{distanceKm != null ? `${Math.round(distanceKm).toLocaleString()} km` : '—'}</Field>
          {(qso.station?.dxcc != null || qso.station?.continent) && (
            <>
              <Field label="DXCC" mono>{qso.station?.dxcc ?? '—'}</Field>
              <Field label="Continent" mono>{qso.station?.continent || '—'}</Field>
              <div />
            </>
          )}
          {qso.comment && (
            <div className="col-span-3">
              <dt className="text-[10px] uppercase tracking-wider text-dark-300 font-ui">Comment</dt>
              <dd className="text-sm text-dark-200 font-ui whitespace-pre-wrap break-words">{qso.comment}</dd>
            </div>
          )}
        </dl>

        {/* Footer: actions */}
        <div className="flex flex-wrap gap-2 justify-end px-5 pb-5">
          <button
            type="button"
            onClick={onShowOnMap}
            disabled={!canShowOnMap}
            title={canShowOnMap ? undefined : 'No location stored for this QSO'}
            className="glass-button px-3 py-1.5 flex items-center gap-1.5 text-sm disabled:opacity-40"
          >
            <MapPin className="w-4 h-4" /> Show on map
          </button>
          <button type="button" onClick={onOpenQrz} className="glass-button px-3 py-1.5 flex items-center gap-1.5 text-sm">
            <ExternalLink className="w-4 h-4" /> QRZ.com
          </button>
          <button type="button" onClick={onEdit} className="glass-button px-3 py-1.5 flex items-center gap-1.5 text-sm">
            <Pencil className="w-4 h-4" /> Edit
          </button>
        </div>
      </div>
    </div>,
    document.body,
  );
}
