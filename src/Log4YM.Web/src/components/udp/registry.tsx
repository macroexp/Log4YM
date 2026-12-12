import type { ComponentType } from 'react';
import type { UdpIntegrationConfig, UdpIntegrationType } from '../../store/settingsStore';
import { WsjtxOptionsForm, WsjtxSetupHelp } from './wsjtx';

export interface UdpIntegrationFormProps {
  integration: UdpIntegrationConfig;
  onChange: (changes: Partial<UdpIntegrationConfig>) => void;
}

/**
 * Per-type UI. Adding a protocol means adding its server-side IUdpProtocol, an entry in
 * UDP_INTEGRATION_TYPES (utils/udpIntegrations) and an entry here; the list, port,
 * multicast, forwarding and status UI are shared.
 */
export interface UdpIntegrationUi {
  OptionsForm?: ComponentType<UdpIntegrationFormProps>;
  SetupHelp?: ComponentType<{ integration: UdpIntegrationConfig }>;
}

export const UDP_INTEGRATION_UI: Record<UdpIntegrationType, UdpIntegrationUi> = {
  Wsjtx: {
    OptionsForm: WsjtxOptionsForm,
    SetupHelp: WsjtxSetupHelp,
  },
};
