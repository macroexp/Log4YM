import type { UdpIntegrationConfig, WsjtxLogMode } from '../../store/settingsStore';
import type { UdpIntegrationFormProps } from './registry';

const LOG_MODES: { value: WsjtxLogMode; title: string; description: string }[] = [
  {
    value: 'AutoLog',
    title: 'Log automatically',
    description: 'Save the QSO to the log as soon as WSJT-X logs it. Duplicates are skipped.',
  },
  {
    value: 'Prefill',
    title: 'Fill Log Entry for review',
    description: 'Load the QSO into the Log Entry panel so you can check it and press Log yourself.',
  },
];

export function WsjtxOptionsForm({ integration, onChange }: UdpIntegrationFormProps) {
  const options = { logMode: 'AutoLog' as WsjtxLogMode, followQsoInProgress: true, ...integration.wsjtx };
  const logMode = options.logMode;
  const followId = `follow-${integration.id}`;
  return (
    <div className="space-y-4">
    <label
      htmlFor={followId}
      className="flex items-start gap-3 p-3 rounded-lg border border-glass-100 bg-dark-700 cursor-pointer"
    >
      <input
        id={followId}
        type="checkbox"
        checked={options.followQsoInProgress}
        onChange={(e) => onChange({ wsjtx: { ...options, followQsoInProgress: e.target.checked } })}
        className="mt-1"
      />
      <span>
        <span className="block text-sm text-dark-200">Follow QSOs as they start</span>
        <span className="block text-xs text-dark-400 mt-0.5">
          When you start calling a station, show it in Log Entry right away so its QRZ details,
          map and log history load before the QSO is over.
        </span>
      </span>
    </label>
    <fieldset>
      <legend className="block text-sm font-medium text-dark-200 mb-2">When a QSO is logged in WSJT-X</legend>
      <div className="space-y-2">
        {LOG_MODES.map((m) => (
          <label
            key={m.value}
            className={`flex items-start gap-3 p-3 rounded-lg border cursor-pointer transition-colors ${
              logMode === m.value
                ? 'border-accent-primary/50 bg-accent-primary/10'
                : 'border-glass-100 bg-dark-700 hover:bg-dark-600'
            }`}
          >
            <input
              type="radio"
              name={`log-mode-${integration.id}`}
              value={m.value}
              checked={logMode === m.value}
              onChange={() => onChange({ wsjtx: { ...options, logMode: m.value } })}
              className="mt-1"
            />
            <span>
              <span className="block text-sm text-dark-200">{m.title}</span>
              <span className="block text-xs text-dark-400 mt-0.5">{m.description}</span>
            </span>
          </label>
        ))}
      </div>
    </fieldset>
    </div>
  );
}

export function WsjtxSetupHelp({ integration }: { integration: UdpIntegrationConfig }) {
  const target = integration.multicastEnabled ? integration.multicastAddress : '127.0.0.1';
  return (
    <div className="p-3 bg-dark-700 rounded-lg border border-glass-100">
      <h4 className="text-sm font-medium text-dark-200 mb-2">Setup in WSJT-X</h4>
      <ol className="text-xs text-dark-300 space-y-1.5 list-decimal list-inside">
        <li>Open <span className="text-dark-200">File &gt; Settings &gt; Reporting</span></li>
        <li>
          Under <span className="text-dark-200">UDP Server</span>, set the address to{' '}
          <span className="font-mono text-dark-200">{target}</span> and the port to{' '}
          <span className="font-mono text-dark-200">{integration.listenPort}</span>
        </li>
        {integration.multicastEnabled && (
          <li>Under <span className="text-dark-200">Outgoing interfaces</span>, tick loopback (and your LAN if Log4YM runs on another PC)</li>
        )}
        <li>Enable this integration and press <span className="text-dark-200">Save</span></li>
      </ol>
      <p className="text-xs text-dark-400 mt-2">
        WSJT-X sends a QSO when you press OK in its Log QSO dialog. JTDX and MSHV have the same settings.
        If WSJT-X runs on another computer, use this computer's LAN address instead of 127.0.0.1.
        Running more than one WSJT-X (e.g. one per rig)? Add an integration for each, on its own port.
      </p>
    </div>
  );
}
