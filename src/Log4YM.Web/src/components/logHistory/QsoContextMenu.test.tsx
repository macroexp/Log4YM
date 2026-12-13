import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { QsoContextMenu, type QsoContextMenuProps } from './QsoContextMenu';
import { QsoInfoCard } from './QsoInfoCard';
import type { QsoResponse } from '../../api/client';

const qso: QsoResponse = {
  id: 'q1',
  callsign: 'EI6LF',
  qsoDate: '2026-12-12T00:00:00Z',
  timeOn: '2015',
  timeOff: '2016',
  band: '20m',
  mode: 'FT8',
  frequency: 14075.5,
  rstSent: '-10',
  rstRcvd: '-07',
  grid: 'IO63',
  station: { name: 'Brian', country: 'Ireland', dxcc: 245, continent: 'EU' },
  comment: 'Tnx for the QSO',
  createdAt: '2026-12-12T20:16:00Z',
};

const renderMenu = (overrides: Partial<QsoContextMenuProps> = {}) => {
  const props: QsoContextMenuProps = {
    qso, x: 50, y: 60, canShowOnMap: true,
    onInfo: vi.fn(), onShowOnMap: vi.fn(), onOpenQrz: vi.fn(), onFilterCallsign: vi.fn(),
    onEdit: vi.fn(), onDelete: vi.fn(), onClose: vi.fn(),
    ...overrides,
  };
  render(<QsoContextMenu {...props} />);
  return props;
};

describe('QsoContextMenu', () => {
  it('lists the actions for the QSO', () => {
    renderMenu();
    expect(screen.getByRole('menu', { name: 'Actions for EI6LF' })).toBeInTheDocument();
    expect(screen.getAllByRole('menuitem').map((i) => i.textContent)).toEqual([
      'QSO details', 'Show on map', 'Open on QRZ.com', 'All QSOs with EI6LF', 'Edit QSO', 'Delete QSO',
    ]);
  });

  it.each([
    ['QSO details', 'onInfo'],
    ['Show on map', 'onShowOnMap'],
    ['Open on QRZ.com', 'onOpenQrz'],
    ['All QSOs with EI6LF', 'onFilterCallsign'],
    ['Edit QSO', 'onEdit'],
    ['Delete QSO', 'onDelete'],
  ] as const)('"%s" runs its action and closes the menu', (label, handler) => {
    const props = renderMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: label }));
    expect(props[handler]).toHaveBeenCalledTimes(1);
    expect(props.onClose).toHaveBeenCalled();
  });

  it('disables Show on map when the QSO has no location', () => {
    const props = renderMenu({ canShowOnMap: false });
    const item = screen.getByRole('menuitem', { name: 'Show on map' });
    expect(item).toBeDisabled();
    expect(item).toHaveAttribute('title', 'No location stored for this QSO');
    fireEvent.click(item);
    expect(props.onShowOnMap).not.toHaveBeenCalled();
  });

  it('focuses the first item and moves with the arrow keys', () => {
    renderMenu();
    const items = screen.getAllByRole('menuitem');
    expect(items[0]).toHaveFocus();
    fireEvent.keyDown(document, { key: 'ArrowDown' });
    expect(items[1]).toHaveFocus();
    fireEvent.keyDown(document, { key: 'ArrowUp' });
    fireEvent.keyDown(document, { key: 'ArrowUp' });
    expect(items[items.length - 1]).toHaveFocus();
  });

  it('closes on Escape and on a click outside, but not on a click inside', () => {
    const props = renderMenu();
    fireEvent.mouseDown(screen.getByRole('menu'));
    expect(props.onClose).not.toHaveBeenCalled();
    fireEvent.keyDown(document, { key: 'Escape' });
    expect(props.onClose).toHaveBeenCalledTimes(1);
    fireEvent.mouseDown(document.body);
    expect(props.onClose).toHaveBeenCalledTimes(2);
  });
});

describe('QsoInfoCard', () => {
  const renderCard = (canShowOnMap = true) => {
    const props = {
      qso, bearing: 47.6, distanceKm: 5480.4, canShowOnMap,
      onShowOnMap: vi.fn(), onOpenQrz: vi.fn(), onEdit: vi.fn(), onClose: vi.fn(),
    };
    render(<QsoInfoCard {...props} />);
    return props;
  };

  it('shows the logged details', () => {
    renderCard();
    expect(screen.getByRole('dialog', { name: 'QSO with EI6LF' })).toBeInTheDocument();
    expect(screen.getByText('Brian')).toBeInTheDocument();
    expect(screen.getByText('2026-12-12')).toBeInTheDocument();
    expect(screen.getByText('20:15–20:16')).toBeInTheDocument();
    expect(screen.getByText('14.0755 MHz')).toBeInTheDocument();
    expect(screen.getByText('48°')).toBeInTheDocument();
    expect(screen.getByText('5,480 km')).toBeInTheDocument();
    expect(screen.getByText('245')).toBeInTheDocument();
    expect(screen.getByText('Tnx for the QSO')).toBeInTheDocument();
  });

  it('runs its actions', () => {
    const props = renderCard();
    fireEvent.click(screen.getByRole('button', { name: /Show on map/ }));
    fireEvent.click(screen.getByRole('button', { name: /QRZ\.com/ }));
    fireEvent.click(screen.getByRole('button', { name: /Edit/ }));
    expect(props.onShowOnMap).toHaveBeenCalled();
    expect(props.onOpenQrz).toHaveBeenCalled();
    expect(props.onEdit).toHaveBeenCalled();
  });

  it('closes on Escape, the close button and the backdrop', () => {
    const props = renderCard();
    fireEvent.keyDown(document, { key: 'Escape' });
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    fireEvent.mouseDown(screen.getByRole('dialog').parentElement!);
    expect(props.onClose).toHaveBeenCalledTimes(3);
  });

  it('disables Show on map without a location', () => {
    renderCard(false);
    expect(screen.getByRole('button', { name: /Show on map/ })).toBeDisabled();
  });
});
