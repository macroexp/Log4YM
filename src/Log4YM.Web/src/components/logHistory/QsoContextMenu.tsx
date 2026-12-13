import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { ExternalLink, Filter, Contact, MapPin, Pencil, Trash2 } from 'lucide-react';
import type { QsoResponse } from '../../api/client';
import { clampMenuPosition } from '../../utils/logHistoryActions';

export interface QsoContextMenuProps {
  qso: QsoResponse;
  /** Viewport coordinates of the right-click */
  x: number;
  y: number;
  /** False when the QSO has no stored location, so it can't be mapped */
  canShowOnMap: boolean;
  onInfo: () => void;
  onShowOnMap: () => void;
  onOpenQrz: () => void;
  onFilterCallsign: () => void;
  onEdit: () => void;
  onDelete: () => void;
  onClose: () => void;
}

interface ItemProps {
  icon: ReactNode;
  label: string;
  hint?: string;
  disabled?: boolean;
  danger?: boolean;
  onSelect: () => void;
}

function MenuItem({ icon, label, hint, disabled, danger, onSelect }: ItemProps) {
  return (
    <button
      type="button"
      role="menuitem"
      disabled={disabled}
      title={hint}
      onClick={onSelect}
      className={`w-full flex items-center gap-2.5 px-3 py-1.5 text-left text-sm font-ui rounded
        focus:outline-none focus:bg-dark-600 hover:bg-dark-600
        disabled:opacity-40 disabled:hover:bg-transparent disabled:cursor-not-allowed
        ${danger ? 'text-accent-danger' : 'text-dark-200'}`}
    >
      <span className="w-4 h-4 flex items-center justify-center shrink-0">{icon}</span>
      <span className="flex-1 truncate">{label}</span>
    </button>
  );
}

/** Right-click menu for a Log History row. */
export function QsoContextMenu({
  qso, x, y, canShowOnMap,
  onInfo, onShowOnMap, onOpenQrz, onFilterCallsign, onEdit, onDelete, onClose,
}: QsoContextMenuProps) {
  const menuRef = useRef<HTMLDivElement>(null);
  const [pos, setPos] = useState({ x, y });

  // Keep the menu on screen once its size is known
  useLayoutEffect(() => {
    const el = menuRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    setPos(clampMenuPosition(x, y, { width: rect.width, height: rect.height },
      { width: window.innerWidth, height: window.innerHeight }));
  }, [x, y]);

  // Focus the first item so the keyboard works straight away
  useEffect(() => {
    menuRef.current?.querySelector<HTMLButtonElement>('[role="menuitem"]:not([disabled])')?.focus();
  }, [qso.id]);

  // Close on outside click, Escape, scroll, resize or window blur
  useEffect(() => {
    const onPointerDown = (e: MouseEvent) => {
      if (!menuRef.current?.contains(e.target as Node)) onClose();
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        onClose();
        return;
      }
      if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      const items = Array.from(
        menuRef.current?.querySelectorAll<HTMLButtonElement>('[role="menuitem"]:not([disabled])') ?? [],
      );
      if (items.length === 0) return;
      e.preventDefault();
      const i = items.indexOf(document.activeElement as HTMLButtonElement);
      const next = e.key === 'ArrowDown' ? (i + 1) % items.length : (i - 1 + items.length) % items.length;
      items[next].focus();
    };
    const onScroll = (e: Event) => {
      if (!menuRef.current?.contains(e.target as Node)) onClose();
    };
    document.addEventListener('mousedown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    window.addEventListener('scroll', onScroll, true);
    window.addEventListener('resize', onClose);
    window.addEventListener('blur', onClose);
    return () => {
      document.removeEventListener('mousedown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('scroll', onScroll, true);
      window.removeEventListener('resize', onClose);
      window.removeEventListener('blur', onClose);
    };
  }, [onClose]);

  // Run an action, then close
  const select = (action: () => void) => () => {
    onClose();
    action();
  };

  return createPortal(
    <div
      ref={menuRef}
      role="menu"
      aria-label={`Actions for ${qso.callsign}`}
      onContextMenu={(e) => e.preventDefault()}
      style={{ left: pos.x, top: pos.y }}
      className="fixed z-[60] min-w-[200px] p-1 bg-dark-800 border border-glass-200 rounded-lg shadow-xl"
    >
      <div className="px-3 pt-1 pb-1.5 mb-1 border-b border-glass-100 font-mono font-bold text-accent-primary text-sm">
        {qso.callsign}
        <span className="ml-2 font-normal text-dark-300 text-xs">{qso.band} · {qso.mode}</span>
      </div>
      <MenuItem icon={<Contact className="w-4 h-4" />} label="QSO details" onSelect={select(onInfo)} />
      <MenuItem
        icon={<MapPin className="w-4 h-4" />}
        label="Show on map"
        disabled={!canShowOnMap}
        hint={canShowOnMap ? undefined : 'No location stored for this QSO'}
        onSelect={select(onShowOnMap)}
      />
      <MenuItem icon={<ExternalLink className="w-4 h-4" />} label="Open on QRZ.com" onSelect={select(onOpenQrz)} />
      <MenuItem
        icon={<Filter className="w-4 h-4" />}
        label={`All QSOs with ${qso.callsign}`}
        onSelect={select(onFilterCallsign)}
      />
      <div className="my-1 border-t border-glass-100" role="separator" />
      <MenuItem icon={<Pencil className="w-4 h-4" />} label="Edit QSO" onSelect={select(onEdit)} />
      <MenuItem icon={<Trash2 className="w-4 h-4" />} label="Delete QSO" danger onSelect={select(onDelete)} />
    </div>,
    document.body,
  );
}
