import { useEffect, useState } from 'react';
import { AlertCircle, CheckCircle, Loader2 } from 'lucide-react';
import type { UdpIntegrationStatusEvent } from '../../api/signalr';
import { isReceiving, secondsAgo } from '../../utils/udpIntegrations';

const RESULT_TEXT: Record<string, string> = {
  Logged: 'logged',
  Duplicate: 'skipped (already in log)',
  Prefilled: 'sent to Log Entry',
  Invalid: 'ignored (invalid ADIF)',
  Error: 'failed — see server log',
};

export function UdpIntegrationStatusLine({
  status,
  enabled,
  conflictWith,
}: {
  status: UdpIntegrationStatusEvent | undefined;
  enabled: boolean;
  conflictWith?: string;
}) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const id = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(id);
  }, []);

  if (!enabled) {
    return <p className="text-xs text-dark-400">Listener is off.</p>;
  }
  if (conflictWith) {
    return (
      <p className="text-xs text-amber-400 flex items-start gap-1.5" role="alert">
        <AlertCircle className="w-3.5 h-3.5 mt-0.5 flex-shrink-0" />
        Port is also used by '{conflictWith}'. Give each integration its own port.
      </p>
    );
  }
  if (!status || !status.enabled) {
    return (
      <p className="text-xs text-dark-300 flex items-center gap-1.5">
        <Loader2 className="w-3.5 h-3.5 animate-spin" />
        Save settings to start the listener.
      </p>
    );
  }
  if (status.errorMessage) {
    return (
      <p className="text-xs text-red-400 flex items-start gap-1.5" role="alert">
        <AlertCircle className="w-3.5 h-3.5 mt-0.5 flex-shrink-0" />
        {status.errorMessage}
      </p>
    );
  }

  const ago = secondsAgo(status.lastMessageUtc, now);
  const heard = isReceiving(status, now);

  return (
    <div className="space-y-1 text-xs">
      <p className="text-dark-200 flex items-center gap-1.5">
        <CheckCircle className="w-3.5 h-3.5 text-accent-success" />
        Listening on UDP port {status.port}{status.multicast ? ' (multicast)' : ''}
      </p>
      <p className={heard ? 'text-accent-success' : 'text-dark-400'}>
        {heard
          ? `Receiving from ${status.clientId}${status.clientVersion ? ` ${status.clientVersion}` : ''} (last message ${ago}s ago)`
          : 'Waiting for the program — nothing received yet.'}
      </p>
      {status.lastLogResult && (
        <p className={status.lastLogResult === 'Error' || status.lastLogResult === 'Invalid' ? 'text-red-400' : 'text-dark-300'}>
          Last QSO:{' '}
          {status.lastLoggedCallsign && (
            <><span className="font-mono text-dark-200">{status.lastLoggedCallsign}</span>{' '}</>
          )}
          {RESULT_TEXT[status.lastLogResult] ?? status.lastLogResult}
        </p>
      )}
    </div>
  );
}
