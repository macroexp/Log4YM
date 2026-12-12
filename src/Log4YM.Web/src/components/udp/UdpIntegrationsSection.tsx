import { useState } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import { useSettingsStore, type UdpIntegrationConfig, type UdpIntegrationType } from '../../store/settingsStore';
import { useAppStore } from '../../store/appStore';
import { UDP_INTEGRATION_TYPES, findPortConflicts, isReceiving } from '../../utils/udpIntegrations';
import { UDP_INTEGRATION_UI } from './registry';
import { UdpIntegrationStatusLine } from './UdpIntegrationStatusLine';

function Toggle({ checked, onChange, labelId }: { checked: boolean; onChange: () => void; labelId: string }) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-labelledby={labelId}
      onClick={onChange}
      className={`relative w-11 h-6 rounded-full transition-colors flex-shrink-0 ${checked ? 'bg-accent-primary' : 'bg-dark-500'}`}
    >
      <span className={`absolute top-0.5 left-0.5 w-5 h-5 bg-white rounded-full transition-transform ${checked ? 'translate-x-5' : ''}`} />
    </button>
  );
}

function IntegrationEditor({
  integration,
  conflictWith,
  onRemove,
}: {
  integration: UdpIntegrationConfig;
  conflictWith?: string;
  onRemove: () => void;
}) {
  const updateUdpIntegration = useSettingsStore((s) => s.updateUdpIntegration);
  const status = useAppStore((s) => s.udpIntegrationStatuses[integration.id]);
  const update = (changes: Partial<UdpIntegrationConfig>) => updateUdpIntegration(integration.id, changes);
  const ui = UDP_INTEGRATION_UI[integration.type];
  const info = UDP_INTEGRATION_TYPES[integration.type];

  // Keep the raw textarea text so typing a newline isn't immediately stripped
  const [forwardText, setForwardText] = useState(() => integration.forwardTo.join('\n'));
  const onForwardChange = (text: string) => {
    setForwardText(text);
    update({ forwardTo: text.split(/[\n,]/).map((l) => l.trim()).filter(Boolean) });
  };

  const id = integration.id;

  return (
    <div className="space-y-5" data-testid="udp-integration-editor">
      <div className="flex items-end gap-3">
        <div className="flex-1">
          <label htmlFor={`udp-name-${id}`} className="block text-sm font-medium text-dark-200 mb-1">Name</label>
          <input
            id={`udp-name-${id}`}
            type="text"
            value={integration.name}
            onChange={(e) => update({ name: e.target.value })}
            className="glass-input w-full"
          />
        </div>
        <button
          type="button"
          onClick={onRemove}
          className="flex items-center gap-1.5 px-3 py-2 text-sm rounded-lg text-red-400 hover:bg-red-900/20 transition-colors"
        >
          <Trash2 className="w-4 h-4" />
          Remove
        </button>
      </div>
      <p className="text-xs text-dark-400 -mt-3">{info.label}</p>

      <div className="flex items-center justify-between p-3 bg-dark-700 rounded-lg">
        <div>
          <span className="text-sm font-medium text-dark-200" id={`udp-enable-${id}`}>Enabled</span>
          <p className="text-xs text-dark-400 mt-0.5">Listen for UDP messages from this program</p>
        </div>
        <Toggle checked={integration.enabled} onChange={() => update({ enabled: !integration.enabled })} labelId={`udp-enable-${id}`} />
      </div>

      <div className="p-3 bg-dark-700/50 rounded-lg border border-glass-100" data-testid="udp-integration-status">
        <UdpIntegrationStatusLine status={status} enabled={integration.enabled} conflictWith={conflictWith} />
      </div>

      {ui.OptionsForm && <ui.OptionsForm integration={integration} onChange={update} />}

      <div>
        <label htmlFor={`udp-port-${id}`} className="block text-sm font-medium text-dark-200 mb-1">UDP Port</label>
        <input
          id={`udp-port-${id}`}
          type="number"
          value={integration.listenPort}
          onChange={(e) => update({ listenPort: parseInt(e.target.value) || info.defaultPort })}
          className="glass-input w-32"
          min={1024}
          max={65535}
        />
        <p className="text-xs text-dark-400 mt-1">Default: {info.defaultPort}</p>
      </div>

      <div className="space-y-3">
        <div className="flex items-center justify-between p-3 bg-dark-700 rounded-lg">
          <div>
            <span className="text-sm font-medium text-dark-200" id={`udp-multicast-${id}`}>Use Multicast</span>
            <p className="text-xs text-dark-400 mt-0.5">Lets GridTracker, JTAlert and Log4YM all receive at once</p>
          </div>
          <Toggle
            checked={integration.multicastEnabled}
            onChange={() => update({ multicastEnabled: !integration.multicastEnabled })}
            labelId={`udp-multicast-${id}`}
          />
        </div>
        {integration.multicastEnabled && (
          <div>
            <label htmlFor={`udp-group-${id}`} className="block text-sm font-medium text-dark-200 mb-1">Multicast Group</label>
            <input
              id={`udp-group-${id}`}
              type="text"
              value={integration.multicastAddress}
              onChange={(e) => update({ multicastAddress: e.target.value.trim() })}
              className="glass-input w-64 font-mono"
              placeholder="224.0.0.1"
            />
            <p className="text-xs text-dark-400 mt-1">Must match the address the program sends to.</p>
          </div>
        )}
      </div>

      <div>
        <label htmlFor={`udp-forward-${id}`} className="block text-sm font-medium text-dark-200 mb-1">
          Forward to (optional)
        </label>
        <textarea
          id={`udp-forward-${id}`}
          value={forwardText}
          onChange={(e) => onForwardChange(e.target.value)}
          className="glass-input w-64 h-20 font-mono text-sm"
          placeholder={'127.0.0.1:2238\n127.0.0.1:2333'}
        />
        <p className="text-xs text-dark-400 mt-1">
          One <span className="font-mono">host:port</span> per line. Every message received is re-sent there,
          so other programs keep working when the sender only sends to Log4YM.
        </p>
      </div>

      {ui.SetupHelp && <ui.SetupHelp integration={integration} />}
    </div>
  );
}

export function UdpIntegrationsSection() {
  const integrations = useSettingsStore((s) => s.settings.udpIntegrations);
  const addUdpIntegration = useSettingsStore((s) => s.addUdpIntegration);
  const removeUdpIntegration = useSettingsStore((s) => s.removeUdpIntegration);
  const statuses = useAppStore((s) => s.udpIntegrationStatuses);
  const [selectedId, setSelectedId] = useState<string | null>(null);

  const conflicts = findPortConflicts(integrations);
  const selected = integrations.find((i) => i.id === selectedId) ?? integrations[0];

  const add = (type: UdpIntegrationType) => setSelectedId(addUdpIntegration(type));
  const remove = (id: string) => {
    const index = integrations.findIndex((i) => i.id === id);
    removeUdpIntegration(id);
    const next = integrations.filter((i) => i.id !== id)[Math.max(0, index - 1)];
    setSelectedId(next?.id ?? null);
  };

  return (
    <div className="space-y-6">
      <div>
        <h3 className="text-lg font-semibold font-ui text-dark-200 mb-1">UDP Integrations</h3>
        <p className="text-sm text-dark-300">
          Connect programs that talk to loggers over UDP. Add one integration per program instance,
          each on its own port.
        </p>
      </div>

      <div className="flex flex-wrap gap-2">
        {(Object.keys(UDP_INTEGRATION_TYPES) as UdpIntegrationType[]).map((type) => (
          <button
            key={type}
            type="button"
            onClick={() => add(type)}
            className="flex items-center gap-1.5 px-3 py-1.5 text-sm rounded-lg bg-dark-700 text-dark-200 hover:bg-dark-600 border border-glass-100"
          >
            <Plus className="w-4 h-4" />
            Add {UDP_INTEGRATION_TYPES[type].label}
          </button>
        ))}
      </div>

      {integrations.length === 0 ? (
        <p className="text-sm text-dark-400 p-4 bg-dark-700/50 rounded-lg border border-glass-100">
          No integrations yet. Add one above to get started.
        </p>
      ) : (
        <>
          <ul className="space-y-1" aria-label="UDP integrations">
            {integrations.map((i) => {
              const status = statuses[i.id];
              const problem = Boolean(conflicts[i.id] || (i.enabled && status?.errorMessage));
              const dot = !i.enabled
                ? 'bg-dark-500'
                : problem
                  ? 'bg-red-400'
                  : isReceiving(status)
                    ? 'bg-accent-success'
                    : 'bg-amber-400';
              return (
                <li key={i.id}>
                  <button
                    type="button"
                    onClick={() => setSelectedId(i.id)}
                    aria-current={selected?.id === i.id}
                    className={`w-full flex items-center gap-3 px-3 py-2 rounded-lg text-left transition-colors ${
                      selected?.id === i.id ? 'bg-dark-600 border border-accent-primary/40' : 'bg-dark-700 hover:bg-dark-600 border border-transparent'
                    }`}
                  >
                    <span className={`w-2 h-2 rounded-full flex-shrink-0 ${dot}`} aria-hidden />
                    <span className="flex-1 text-sm text-dark-200 truncate">{i.name}</span>
                    <span className="text-xs text-dark-400">{UDP_INTEGRATION_TYPES[i.type].defaultName}</span>
                    <span className="text-xs font-mono text-dark-400">:{i.listenPort}</span>
                  </button>
                </li>
              );
            })}
          </ul>

          {selected && (
            <IntegrationEditor
              key={selected.id}
              integration={selected}
              conflictWith={conflicts[selected.id]}
              onRemove={() => remove(selected.id)}
            />
          )}
        </>
      )}
    </div>
  );
}
