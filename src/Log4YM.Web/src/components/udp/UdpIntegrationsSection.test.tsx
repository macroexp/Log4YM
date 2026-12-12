import { describe, it, expect, beforeEach } from 'vitest';
import { render, screen, fireEvent, within } from '@testing-library/react';
import { UdpIntegrationsSection } from './UdpIntegrationsSection';
import { useSettingsStore } from '../../store/settingsStore';
import { useAppStore } from '../../store/appStore';
import type { UdpIntegrationStatusEvent } from '../../api/signalr';

const integrations = () => useSettingsStore.getState().settings.udpIntegrations;

const status = (integrationId: string, overrides: Partial<UdpIntegrationStatusEvent> = {}): UdpIntegrationStatusEvent => ({
  integrationId,
  name: 'WSJT-X',
  type: 'Wsjtx',
  enabled: true,
  listening: true,
  port: 2237,
  multicast: false,
  errorMessage: null,
  clientId: null,
  clientVersion: null,
  lastMessageUtc: null,
  lastLoggedCallsign: null,
  lastLogResult: null,
  ...overrides,
});

describe('UdpIntegrationsSection', () => {
  beforeEach(() => {
    useSettingsStore.getState().resetSettings();
    useSettingsStore.setState({ isDirty: false });
    useAppStore.setState({ udpIntegrationStatuses: {} });
  });

  describe('list', () => {
    it('shows an empty state with an add button per type', () => {
      render(<UdpIntegrationsSection />);

      expect(screen.getByText(/No integrations yet/)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Add WSJT-X / JTDX / MSHV' })).toBeInTheDocument();
    });

    it('adds an integration and opens it', () => {
      render(<UdpIntegrationsSection />);

      fireEvent.click(screen.getByRole('button', { name: 'Add WSJT-X / JTDX / MSHV' }));

      expect(integrations()).toHaveLength(1);
      expect(screen.getByLabelText('Name')).toHaveValue('WSJT-X');
      expect(screen.getByLabelText('UDP Port')).toHaveValue(2237);
    });

    it('lists several instances and switches between them', () => {
      render(<UdpIntegrationsSection />);
      const add = screen.getByRole('button', { name: 'Add WSJT-X / JTDX / MSHV' });
      fireEvent.click(add);
      fireEvent.click(add);

      const list = screen.getByRole('list', { name: 'UDP integrations' });
      expect(within(list).getAllByRole('button')).toHaveLength(2);
      // Newly added one is selected
      expect(screen.getByLabelText('Name')).toHaveValue('WSJT-X 2');
      expect(screen.getByLabelText('UDP Port')).toHaveValue(2238);

      fireEvent.click(within(list).getAllByRole('button')[0]);
      expect(screen.getByLabelText('Name')).toHaveValue('WSJT-X');
    });

    it('removes the selected integration', () => {
      useSettingsStore.getState().addUdpIntegration('Wsjtx');
      const second = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      render(<UdpIntegrationsSection />);
      fireEvent.click(within(screen.getByRole('list', { name: 'UDP integrations' })).getByRole('button', { name: /WSJT-X 2/ }));

      fireEvent.click(screen.getByRole('button', { name: 'Remove' }));

      expect(integrations().map((i) => i.id)).not.toContain(second);
      expect(screen.getByLabelText('Name')).toHaveValue('WSJT-X');
    });

    it('returns to the empty state after removing the last one', () => {
      useSettingsStore.getState().addUdpIntegration('Wsjtx');
      render(<UdpIntegrationsSection />);

      fireEvent.click(screen.getByRole('button', { name: 'Remove' }));

      expect(screen.getByText(/No integrations yet/)).toBeInTheDocument();
    });
  });

  describe('editor', () => {
    let id: string;
    beforeEach(() => {
      id = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      useSettingsStore.setState({ isDirty: false });
    });

    it('renames the integration', () => {
      render(<UdpIntegrationsSection />);

      fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'IC-7300' } });

      expect(integrations()[0].name).toBe('IC-7300');
      expect(useSettingsStore.getState().isDirty).toBe(true);
    });

    it('enables the integration', () => {
      render(<UdpIntegrationsSection />);

      fireEvent.click(screen.getByRole('switch', { name: 'Enabled' }));

      expect(integrations()[0].enabled).toBe(true);
    });

    it('defaults to logging automatically and can switch to prefill', () => {
      render(<UdpIntegrationsSection />);
      expect(screen.getByRole('radio', { name: /Log automatically/ })).toBeChecked();

      fireEvent.click(screen.getByRole('radio', { name: /Fill Log Entry for review/ }));

      expect(integrations()[0].wsjtx).toEqual({ logMode: 'Prefill', followQsoInProgress: true });
    });

    it('follows QSOs as they start by default, and can be turned off', () => {
      render(<UdpIntegrationsSection />);
      const follow = screen.getByRole('checkbox', { name: /Follow QSOs as they start/ });
      expect(follow).toBeChecked();

      fireEvent.click(follow);

      expect(integrations()[0].wsjtx).toEqual({ logMode: 'AutoLog', followQsoInProgress: false });
    });

    it('keeps the follow setting when changing the log mode', () => {
      render(<UdpIntegrationsSection />);
      fireEvent.click(screen.getByRole('checkbox', { name: /Follow QSOs as they start/ }));

      fireEvent.click(screen.getByRole('radio', { name: /Fill Log Entry for review/ }));

      expect(integrations()[0].wsjtx).toEqual({ logMode: 'Prefill', followQsoInProgress: false });
    });

    it('changes the port', () => {
      render(<UdpIntegrationsSection />);

      fireEvent.change(screen.getByLabelText('UDP Port'), { target: { value: '2240' } });

      expect(integrations()[0].listenPort).toBe(2240);
    });

    it('shows the multicast group only when multicast is on', () => {
      render(<UdpIntegrationsSection />);
      expect(screen.queryByLabelText('Multicast Group')).not.toBeInTheDocument();

      fireEvent.click(screen.getByRole('switch', { name: 'Use Multicast' }));

      expect(screen.getByLabelText('Multicast Group')).toHaveValue('224.0.0.1');
      expect(integrations()[0].multicastEnabled).toBe(true);
    });

    it('stores forward addresses one per line, ignoring blanks', () => {
      render(<UdpIntegrationsSection />);

      fireEvent.change(screen.getByLabelText(/Forward to/), {
        target: { value: '127.0.0.1:2238\n\n 192.168.1.5:2333 \n' },
      });

      expect(integrations()[0].forwardTo).toEqual(['127.0.0.1:2238', '192.168.1.5:2333']);
      expect(screen.getByLabelText(/Forward to/)).toHaveValue('127.0.0.1:2238\n\n 192.168.1.5:2333 \n');
    });

    it('shows the address and port to enter in WSJT-X', () => {
      useSettingsStore.getState().updateUdpIntegration(id, { multicastEnabled: true, multicastAddress: '239.255.0.1', listenPort: 2240 });
      render(<UdpIntegrationsSection />);

      expect(screen.getByText('239.255.0.1', { selector: 'span' })).toBeInTheDocument();
      expect(screen.getByText('2240', { selector: 'span' })).toBeInTheDocument();
    });
  });

  describe('status', () => {
    it('says the listener is off when disabled', () => {
      useSettingsStore.getState().addUdpIntegration('Wsjtx');
      render(<UdpIntegrationsSection />);

      expect(screen.getByTestId('udp-integration-status')).toHaveTextContent('Listener is off.');
    });

    it('shows a listener error from the server', () => {
      const id = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      useSettingsStore.getState().updateUdpIntegration(id, { enabled: true });
      useAppStore.getState().setUdpIntegrationStatus(status(id, { listening: false, errorMessage: 'UDP port 2237 is already in use by another program.' }));

      render(<UdpIntegrationsSection />);

      expect(screen.getByRole('alert')).toHaveTextContent('already in use');
    });

    it('shows which program is sending and the last QSO result', () => {
      const id = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      useSettingsStore.getState().updateUdpIntegration(id, { enabled: true });
      useAppStore.getState().setUdpIntegrationStatus(status(id, {
        clientId: 'WSJT-X', clientVersion: '2.7.0', lastMessageUtc: new Date().toISOString(),
        lastLoggedCallsign: 'K1ABC', lastLogResult: 'Duplicate',
      }));

      render(<UdpIntegrationsSection />);

      const box = screen.getByTestId('udp-integration-status');
      expect(box).toHaveTextContent('Listening on UDP port 2237');
      expect(box).toHaveTextContent('Receiving from WSJT-X 2.7.0');
      expect(box).toHaveTextContent('K1ABC skipped (already in log)');
    });

    it('shows a failed QSO even when there is no callsign', () => {
      const id = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      useSettingsStore.getState().updateUdpIntegration(id, { enabled: true });
      useAppStore.getState().setUdpIntegrationStatus(status(id, { lastLogResult: 'Invalid' }));

      render(<UdpIntegrationsSection />);

      expect(screen.getByTestId('udp-integration-status')).toHaveTextContent('Last QSO: ignored (invalid ADIF)');
    });

    it('shows each integration its own status', () => {
      const a = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      const b = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      useSettingsStore.getState().updateUdpIntegration(a, { enabled: true });
      useSettingsStore.getState().updateUdpIntegration(b, { enabled: true });
      useAppStore.getState().setUdpIntegrationStatus(status(a, { clientId: 'WSJT-X - IC7300', lastMessageUtc: new Date().toISOString() }));
      useAppStore.getState().setUdpIntegrationStatus(status(b, { port: 2238, clientId: 'WSJT-X - FT991', lastMessageUtc: new Date().toISOString() }));
      render(<UdpIntegrationsSection />);
      const list = screen.getByRole('list', { name: 'UDP integrations' });

      fireEvent.click(within(list).getAllByRole('button')[0]);
      expect(screen.getByTestId('udp-integration-status')).toHaveTextContent('WSJT-X - IC7300');

      fireEvent.click(within(list).getByRole('button', { name: /WSJT-X 2/ }));
      expect(screen.getByTestId('udp-integration-status')).toHaveTextContent('WSJT-X - FT991');
    });

    it('warns when two enabled integrations share a port', () => {
      const a = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      const b = useSettingsStore.getState().addUdpIntegration('Wsjtx');
      useSettingsStore.getState().updateUdpIntegration(a, { enabled: true, name: 'Rig 1' });
      useSettingsStore.getState().updateUdpIntegration(b, { enabled: true, listenPort: 2237 });

      render(<UdpIntegrationsSection />);
      fireEvent.click(within(screen.getByRole('list', { name: 'UDP integrations' })).getByRole('button', { name: /WSJT-X 2/ }));

      expect(screen.getByRole('alert')).toHaveTextContent("Port is also used by 'Rig 1'");
    });
  });
});
