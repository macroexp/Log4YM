import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { ModuleRegistry, AllCommunityModule } from 'ag-grid-community';
import { LogHistoryPlugin } from '../../plugins/LogHistoryPlugin';
import { useAppStore } from '../../store/appStore';
import { useSettingsStore } from '../../store/settingsStore';
import type { QsoResponse } from '../../api/client';

// main.tsx registers the grid modules in the app
ModuleRegistry.registerModules([AllCommunityModule]);

const { getQsos, getStatistics, updateQso } = vi.hoisted(() => ({
  getQsos: vi.fn(),
  getStatistics: vi.fn(),
  updateQso: vi.fn(),
}));

vi.mock('../../api/client', () => ({
  api: { getQsos, getStatistics, updateQso },
}));

const qsos: QsoResponse[] = [
  {
    id: 'q1', callsign: 'EI6LF', qsoDate: '2026-12-12T00:00:00Z', timeOn: '2015', band: '20m', mode: 'FT8',
    frequency: 14075.5, grid: 'IO63', station: { name: 'Brian', country: 'Ireland' }, createdAt: '2026-12-12T20:16:00Z',
  },
  {
    id: 'q2', callsign: 'W1AW', qsoDate: '2026-12-11T00:00:00Z', timeOn: '1800', band: '40m', mode: 'CW',
    createdAt: '2026-12-11T18:01:00Z',
  },
];

function renderPlugin() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return render(<LogHistoryPlugin />, { wrapper });
}

async function rightClickRow(callsign: string) {
  const cell = await screen.findByText(callsign, {}, { timeout: 3000 });
  fireEvent.contextMenu(cell, { clientX: 120, clientY: 140 });
  return screen.findByRole('menu', { name: `Actions for ${callsign}` });
}

describe('LogHistoryPlugin — row context menu', () => {
  beforeEach(() => {
    getQsos.mockReset();
    getQsos.mockResolvedValue({ items: qsos, totalCount: 2, page: 1, pageSize: 50, totalPages: 1 });
    getStatistics.mockReset();
    getStatistics.mockResolvedValue(undefined);
    updateQso.mockReset();
    updateQso.mockResolvedValue({});
    useSettingsStore.getState().resetSettings();
    useSettingsStore.getState().updateStationSettings({ latitude: 42.5, longitude: -83.5 });
    useAppStore.setState({
      focusedCallsign: null,
      focusedCallsignInfo: null,
      logHistoryMapTarget: null,
      logHistoryCallsignFilter: null,
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('opens on right-click and shows the QSO on the map without focusing its callsign', async () => {
    renderPlugin();
    const menu = await rightClickRow('EI6LF');

    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Show on map' }));

    const state = useAppStore.getState();
    expect(state.logHistoryMapTarget).toMatchObject({ callsign: 'EI6LF', latitude: 53.5, longitude: -7, name: 'Brian' });
    expect(state.focusedCallsign).toBeNull();
    expect(state.focusedCallsignInfo).toBeNull();
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });

  it('disables Show on map for a QSO with no location', async () => {
    renderPlugin();
    const menu = await rightClickRow('W1AW');
    expect(within(menu).getByRole('menuitem', { name: 'Show on map' })).toBeDisabled();
  });

  it('opens QRZ.com in a new window', async () => {
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    renderPlugin();
    const menu = await rightClickRow('EI6LF');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Open on QRZ.com' }));
    expect(open).toHaveBeenCalledWith('https://www.qrz.com/db/EI6LF', '_blank', 'noopener,noreferrer');
  });

  it('opens the details card', async () => {
    renderPlugin();
    const menu = await rightClickRow('EI6LF');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'QSO details' }));
    const card = await screen.findByRole('dialog', { name: 'QSO with EI6LF' });
    expect(within(card).getByText('14.0755 MHz')).toBeInTheDocument();
    expect(within(card).getByText(/km$/)).toBeInTheDocument();
  });

  it('filters the log to the callsign', async () => {
    renderPlugin();
    const menu = await rightClickRow('W1AW');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'All QSOs with W1AW' }));
    expect(screen.getByPlaceholderText('Search callsign...')).toHaveValue('W1AW');
    await waitFor(() =>
      expect(getQsos).toHaveBeenLastCalledWith(expect.objectContaining({ callsign: 'W1AW', page: 1 })),
    );
  });

  it('edits the frequency in MHz and saves it in kHz', async () => {
    renderPlugin();
    const menu = await rightClickRow('EI6LF');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Edit QSO' }));

    const input = await screen.findByPlaceholderText('14.074');
    expect(input).toHaveValue(14.0755);

    fireEvent.change(input, { target: { value: '14.074' } });
    fireEvent.click(screen.getByRole('button', { name: /Save Changes/ }));

    await waitFor(() => expect(updateQso).toHaveBeenCalledWith('q1', expect.objectContaining({ frequency: 14074 })));
  });
});
