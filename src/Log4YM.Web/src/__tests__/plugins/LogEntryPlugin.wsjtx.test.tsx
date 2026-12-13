import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { LogEntryPlugin } from '../../plugins/LogEntryPlugin';
import { useAppStore } from '../../store/appStore';
import { useSettingsStore } from '../../store/settingsStore';
import type { WsjtxQsoPrefillEvent, WsjtxQsoInProgressEvent } from '../../api/signalr';

const { createQso, focusCallsign, persistCallsignMapImage } = vi.hoisted(() => ({
  createQso: vi.fn(),
  focusCallsign: vi.fn(),
  persistCallsignMapImage: vi.fn(),
}));

vi.mock('../../api/client', () => ({
  api: { createQso },
}));

vi.mock('../../hooks/useSignalR', () => ({
  useSignalR: () => ({
    focusCallsign,
    persistCallsignMapImage,
  }),
}));

const prefill = (overrides: Partial<WsjtxQsoPrefillEvent> = {}): WsjtxQsoPrefillEvent => ({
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
  comment: 'tnx',
  ...overrides,
});

function renderPlugin() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return render(<LogEntryPlugin />, { wrapper });
}

describe('LogEntryPlugin — WSJT-X prefill', () => {
  beforeEach(() => {
    createQso.mockReset();
    createQso.mockResolvedValue({});
    focusCallsign.mockReset();
    focusCallsign.mockResolvedValue(undefined);
    persistCallsignMapImage.mockReset();
    persistCallsignMapImage.mockResolvedValue(undefined);
    useSettingsStore.getState().resetSettings();
    useSettingsStore.getState().updateRadioSettings({ followRadio: false });
    useAppStore.setState({
      pendingWsjtxQso: null,
      wsjtxQsoInProgress: null,
      lastLoggedQso: null,
      selectedSpot: null,
      focusedCallsignInfo: null,
      selectedRadioId: null,
      callsignMapImages: [],
    });
  });

  it('fills the form from a WSJT-X QSO and keeps its reports', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));

    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));
    expect(screen.getByDisplayValue('20m')).toBeInTheDocument();
    expect(screen.getByDisplayValue('FT8')).toBeInTheDocument();
    expect(screen.getByPlaceholderText('14250')).toHaveValue('14075.123');
    // Mode changed SSB -> FT8; the reports must not be reset to 59
    expect(screen.getByDisplayValue('-10')).toBeInTheDocument();
    expect(screen.getByDisplayValue('-12')).toBeInTheDocument();
    expect(screen.getByPlaceholderText('QSO comment...')).toHaveValue('tnx');
    // Time comes from WSJT-X, not the clock
    expect(screen.getByDisplayValue('2026-12-12')).toBeInTheDocument();
    expect(screen.getByDisplayValue('20:15')).toBeInTheDocument();
  });

  it('shows where the QSO came from and consumes it', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setPendingWsjtxQso(prefill({ sourceId: 'JTDX', integrationName: 'Rig 2' })));

    expect(await screen.findByTestId('wsjtx-prefill-banner')).toHaveTextContent('Loaded from JTDX (Rig 2)');
    expect(useAppStore.getState().pendingWsjtxQso).toBeNull();
  });

  it('names the program once when it matches the integration name', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));

    expect(await screen.findByTestId('wsjtx-prefill-banner')).toHaveTextContent('Loaded from WSJT-X —');
  });

  it('looks up the callsign like a typed one', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));

    await waitFor(() => expect(focusCallsign).toHaveBeenCalledWith('K1ABC', 'log-entry', 'FN42'));
  });

  it('shows modes that are not in the standard list', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setPendingWsjtxQso(prefill({ mode: 'Q65', band: '6m', frequency: 50275 })));

    await waitFor(() => expect(screen.getByDisplayValue('Q65')).toBeInTheDocument());
    expect(screen.getByDisplayValue('6m')).toBeInTheDocument();
  });

  it('logs the reviewed QSO with the WSJT-X time and details', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));

    fireEvent.click(screen.getByRole('button', { name: /Log QSO/ }));

    await waitFor(() => expect(createQso).toHaveBeenCalledTimes(1));
    expect(createQso.mock.calls[0][0]).toMatchObject({
      callsign: 'K1ABC',
      qsoDate: '2026-12-12T20:15:00.000Z',
      timeOn: '201500',
      band: '20m',
      mode: 'FT8',
      frequency: 14075.123,
      rstSent: '-10',
      rstRcvd: '-12',
      grid: 'FN42',
      comment: 'tnx',
    });
  });

  it('removes the banner after logging', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));
    await screen.findByTestId('wsjtx-prefill-banner');

    fireEvent.click(screen.getByRole('button', { name: /Log QSO/ }));

    await waitFor(() => expect(screen.queryByTestId('wsjtx-prefill-banner')).not.toBeInTheDocument());
  });

  it('still resets reports on a later manual mode change', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));
    await waitFor(() => expect(screen.getByDisplayValue('-10')).toBeInTheDocument());

    fireEvent.change(screen.getByDisplayValue('FT8'), { target: { value: 'CW' } });

    await waitFor(() => expect(screen.getAllByDisplayValue('599')).toHaveLength(2));
  });
});

const live = (overrides: Partial<WsjtxQsoInProgressEvent> = {}): WsjtxQsoInProgressEvent => ({
  integrationName: 'WSJT-X',
  sourceId: 'JTDX',
  dxCall: 'K1ABC',
  dxGrid: 'FN42',
  band: '20m',
  frequency: 14075.5,
  mode: 'FT8',
  reportSent: '-07',
  transmitting: true,
  ...overrides,
});

const logged = (callsign: string) => ({
  id: 'q1', callsign, qsoDate: '2026-12-12T20:15:00Z', timeOn: '201500', band: '20m', mode: 'FT8',
});

describe('LogEntryPlugin — following a WSJT-X QSO in progress', () => {
  beforeEach(() => {
    createQso.mockReset();
    createQso.mockResolvedValue({});
    focusCallsign.mockReset();
    focusCallsign.mockResolvedValue(undefined);
    persistCallsignMapImage.mockReset();
    persistCallsignMapImage.mockResolvedValue(undefined);
    useSettingsStore.getState().resetSettings();
    useSettingsStore.getState().updateRadioSettings({ followRadio: false });
    useAppStore.setState({
      pendingWsjtxQso: null,
      wsjtxQsoInProgress: null,
      lastLoggedQso: null,
      selectedSpot: null,
      focusedCallsignInfo: null,
      selectedRadioId: null,
      callsignMapImages: [],
    });
  });

  it('fills the call, band, frequency, mode and report as soon as the QSO starts', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));

    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));
    expect(screen.getByDisplayValue('20m')).toBeInTheDocument();
    expect(screen.getByDisplayValue('FT8')).toBeInTheDocument();
    expect(screen.getByPlaceholderText('14250')).toHaveValue('14075.500');
    expect(screen.getByDisplayValue('-07')).toBeInTheDocument();
    expect(await screen.findByTestId('wsjtx-prefill-banner')).toHaveTextContent('Following JTDX (WSJT-X) — QSO in progress.');
    expect(useAppStore.getState().wsjtxQsoInProgress).toBeNull();
  });

  it('starts the callsign lookup before the QSO is logged', async () => {
    renderPlugin();

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));

    await waitFor(() => expect(focusCallsign).toHaveBeenCalledWith('K1ABC', 'log-entry', 'FN42'));
    expect(createQso).not.toHaveBeenCalled();
  });

  it('updates the report without looking the call up again', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(focusCallsign).toHaveBeenCalledTimes(1));

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportSent: '-03' })));

    await waitFor(() => expect(screen.getByDisplayValue('-03')).toBeInTheDocument());
    expect(focusCallsign).toHaveBeenCalledTimes(1);
  });

  it('keeps what the operator typed in name and comment', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));
    fireEvent.change(screen.getByPlaceholderText('QSO comment...'), { target: { value: 'nice signal' } });

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportSent: '-01' })));

    await waitFor(() => expect(screen.getByDisplayValue('-01')).toBeInTheDocument());
    expect(screen.getByPlaceholderText('QSO comment...')).toHaveValue('nice signal');
  });

  it('switches to the next station', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ dxCall: 'DL1ABC', dxGrid: 'JO62' })));

    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('DL1ABC'));
    expect(focusCallsign).toHaveBeenLastCalledWith('DL1ABC', 'log-entry', 'JO62');
  });

  it('clears the panel when WSJT-X auto-logs the followed QSO', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));

    act(() => useAppStore.getState().setLastLoggedQso(logged('K1ABC')));

    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue(''));
    expect(screen.queryByTestId('wsjtx-prefill-banner')).not.toBeInTheDocument();
  });

  it('does not clear for a different QSO being logged', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));

    act(() => useAppStore.getState().setLastLoggedQso(logged('W1AW')));

    await new Promise((r) => setTimeout(r, 50));
    expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC');
  });

  it('switches to review when WSJT-X hands over the logged QSO (Prefill mode)', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await screen.findByText(/Following JTDX/);

    act(() => useAppStore.getState().setPendingWsjtxQso(prefill({ sourceId: 'JTDX' })));

    expect(await screen.findByTestId('wsjtx-prefill-banner')).toHaveTextContent('Loaded from JTDX (WSJT-X) — review and log it.');
    expect(screen.getByDisplayValue('20:15')).toBeInTheDocument();
  });

  it('does not overwrite a logged QSO waiting for review', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));
    await screen.findByText(/review and log it/);

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ dxCall: 'DL1ABC' })));

    await new Promise((r) => setTimeout(r, 50));
    expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC');
    expect(screen.getByTestId('wsjtx-prefill-banner')).toHaveTextContent('review and log it');
  });

  it('fills the received report once the other station sends it', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByDisplayValue('-07')).toBeInTheDocument());
    expect(screen.getAllByDisplayValue('59')).toHaveLength(1); // received still the default

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportReceived: '-12' })));

    await waitFor(() => expect(screen.getByDisplayValue('-12')).toBeInTheDocument());
    expect(screen.getByDisplayValue('-07')).toBeInTheDocument();
  });

  it('keeps the received report when a later update has none', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportReceived: '-12' })));
    await waitFor(() => expect(screen.getByDisplayValue('-12')).toBeInTheDocument());

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportSent: '-03', reportReceived: null })));

    await waitFor(() => expect(screen.getByDisplayValue('-03')).toBeInTheDocument());
    expect(screen.getByDisplayValue('-12')).toBeInTheDocument();
  });

  it('looks the call up again once its grid is known', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ dxGrid: null })));
    await waitFor(() => expect(focusCallsign).toHaveBeenCalledWith('K1ABC', 'log-entry', undefined));

    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ dxGrid: 'FN42' })));

    await waitFor(() => expect(focusCallsign).toHaveBeenLastCalledWith('K1ABC', 'log-entry', 'FN42'));
    expect(focusCallsign).toHaveBeenCalledTimes(2);
  });

  it('pins the station on the map when WSJT-X auto-logs it', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));
    act(() => useAppStore.setState({
      focusedCallsignInfo: { callsign: 'K1ABC', grid: 'FN42', latitude: 42.5, longitude: -71, country: 'United States' },
    }));

    act(() => useAppStore.getState().setLastLoggedQso(logged('K1ABC')));

    await waitFor(() => expect(persistCallsignMapImage).toHaveBeenCalledTimes(1));
    expect(persistCallsignMapImage.mock.calls[0][0]).toMatchObject({ callsign: 'K1ABC', latitude: 42.5, longitude: -71, grid: 'FN42' });
    expect(useAppStore.getState().callsignMapImages.map((i) => i.callsign)).toContain('K1ABC');
  });

  it('logs the received report with a hand-logged followed QSO', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportReceived: '-12' })));
    await waitFor(() => expect(screen.getByDisplayValue('-12')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /Log QSO/ }));

    await waitFor(() => expect(createQso).toHaveBeenCalledTimes(1));
    expect(createQso.mock.calls[0][0]).toMatchObject({ rstSent: '-07', rstRcvd: '-12' });
  });

  it('lets the operator log a followed QSO by hand', async () => {
    renderPlugin();
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));

    fireEvent.click(screen.getByRole('button', { name: /Log QSO/ }));

    await waitFor(() => expect(createQso).toHaveBeenCalledTimes(1));
    expect(createQso.mock.calls[0][0]).toMatchObject({
      callsign: 'K1ABC', band: '20m', mode: 'FT8', frequency: 14075.5, rstSent: '-07', grid: 'FN42',
    });
    await waitFor(() => expect(screen.queryByTestId('wsjtx-prefill-banner')).not.toBeInTheDocument());
  });
});

describe('LogEntryPlugin — WSJT-X with Follow Radio on', () => {
  // A rig in a data mode reports USB / DATA-U / PKTUSB, which the panel maps to SSB, and
  // isTransmitting flips every Tx cycle, so the radio state changes every few seconds.
  const rig = (overrides: Record<string, unknown> = {}) => ({
    radioId: 'rig1', frequencyHz: 14_074_000, mode: 'PKTUSB', isTransmitting: false, band: '20m', ...overrides,
  });
  const setRig = (state: ReturnType<typeof rig>) =>
    act(() => useAppStore.setState({ radioStates: new Map([['rig1', state]]), selectedRadioId: 'rig1' }));

  beforeEach(() => {
    createQso.mockReset();
    createQso.mockResolvedValue({});
    focusCallsign.mockReset();
    focusCallsign.mockResolvedValue(undefined);
    persistCallsignMapImage.mockReset();
    persistCallsignMapImage.mockResolvedValue(undefined);
    useSettingsStore.getState().resetSettings();
    useSettingsStore.getState().updateRadioSettings({ followRadio: true });
    useAppStore.setState({
      pendingWsjtxQso: null, wsjtxQsoInProgress: null, lastLoggedQso: null,
      selectedSpot: null, focusedCallsignInfo: null, radioStates: new Map(), selectedRadioId: null,
    });
  });

  it('keeps the WSJT-X mode and reports while the rig keeps updating (following)', async () => {
    renderPlugin();
    setRig(rig());
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportSent: '-07' })));
    await waitFor(() => expect(screen.getByDisplayValue('-07')).toBeInTheDocument());

    setRig(rig({ isTransmitting: true }));
    setRig(rig({ isTransmitting: false }));
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live({ reportSent: '-03' })));
    setRig(rig({ isTransmitting: true }));

    await waitFor(() => expect(screen.getByDisplayValue('-03')).toBeInTheDocument());
    expect(screen.getByDisplayValue('FT8')).toBeInTheDocument();
    expect(screen.getByPlaceholderText('14250')).toHaveValue('14075.500');
  });

  it('keeps the logged QSO for review while the rig keeps updating (prefill)', async () => {
    renderPlugin();
    setRig(rig());
    act(() => useAppStore.getState().setPendingWsjtxQso(prefill()));
    await waitFor(() => expect(screen.getByDisplayValue('-12')).toBeInTheDocument());

    setRig(rig({ isTransmitting: true }));
    setRig(rig({ isTransmitting: false }));

    await new Promise((r) => setTimeout(r, 50));
    expect(screen.getByDisplayValue('-10')).toBeInTheDocument();
    expect(screen.getByDisplayValue('-12')).toBeInTheDocument();
    expect(screen.getByDisplayValue('FT8')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Log QSO/ }));
    await waitFor(() => expect(createQso).toHaveBeenCalledTimes(1));
    expect(createQso.mock.calls[0][0]).toMatchObject({ mode: 'FT8', rstSent: '-10', rstRcvd: '-12', frequency: 14075.123 });
  });

  it('goes back to following the rig once the WSJT-X QSO is done', async () => {
    renderPlugin();
    setRig(rig());
    act(() => useAppStore.getState().setWsjtxQsoInProgress(live()));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue('K1ABC'));

    act(() => useAppStore.getState().setLastLoggedQso(logged('K1ABC')));
    await waitFor(() => expect(screen.getByPlaceholderText('Callsign')).toHaveValue(''));
    setRig(rig({ frequencyHz: 7_074_000, band: '40m' }));

    await waitFor(() => expect(screen.getByPlaceholderText('14250')).toHaveValue('7074.000'));
    expect(screen.getByDisplayValue('40m')).toBeInTheDocument();
  });
});

describe('LogEntryPlugin — what a save sends', () => {
  beforeEach(() => {
    createQso.mockReset();
    createQso.mockResolvedValue({});
    focusCallsign.mockReset();
    focusCallsign.mockResolvedValue(undefined);
    useSettingsStore.getState().resetSettings();
    useSettingsStore.getState().updateRadioSettings({ followRadio: false });
    useAppStore.setState({
      pendingWsjtxQso: null, wsjtxQsoInProgress: null, lastLoggedQso: null,
      selectedSpot: null, focusedCallsignInfo: null, radioStates: new Map(), selectedRadioId: null,
    });
  });

  it('sends the form, and leaves QRZ-only details for the server to complete', async () => {
    renderPlugin();
    fireEvent.change(screen.getByPlaceholderText('Callsign'), { target: { value: 'K1ABC' } });
    act(() => useAppStore.setState({
      focusedCallsignInfo: { callsign: 'K1ABC', name: 'Robert Smith', grid: 'FN42li', country: 'United States', latitude: 42.36, longitude: -71.06 },
    }));
    // The QRZ name is shown in the form (and so is sent); grid and country are not in the form
    await waitFor(() => expect(screen.getByDisplayValue('Robert Smith')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /Log QSO/ }));

    await waitFor(() => expect(createQso).toHaveBeenCalledTimes(1));
    const sent = createQso.mock.calls[0][0];
    expect(sent).toMatchObject({ callsign: 'K1ABC', name: 'Robert Smith' });
    expect(sent.grid).toBeUndefined();
    expect(sent.country).toBeUndefined();
  });
});
