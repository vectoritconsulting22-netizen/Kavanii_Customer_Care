import { useState } from 'react';
import { errorMessage } from '../api';
import { callsApi, type CallRelatedType } from './contactCentreApi';
import { softphone, useSoftphone } from './contactCentreSoftphone';
import './contactCentre.css';

/**
 * Click-to-call for other screens (Customer 360, trials, leads). It records the call against what it was made from
 * (relatedType customer|trial|lead and relatedId), then rings the number from the sales number through the browser
 * softphone. The call's controls are on the Contact centre page.
 *
 *   <CallButton phone={contact.phone} relatedType="customer" relatedId={customer.id} />
 */
export function CallButton({
  phone,
  relatedType,
  relatedId,
  label = 'Call',
}: {
  phone: string | null | undefined;
  relatedType?: CallRelatedType;
  relatedId?: string;
  label?: string;
}) {
  const sp = useSoftphone();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  if (!phone) return null;

  const onCall = async () => {
    setBusy(true);
    setError(null);
    try {
      const started = await softphone.start();
      if (!started) {
        setError(softphone.state.error ?? "The softphone couldn't start.");
        return;
      }
      const dial = await callsApi.dial(phone, relatedType, relatedId);
      await softphone.dial(dial.to, dial.callId, phone);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <span className="cc-callbutton">
      <button type="button" className="secondary" onClick={onCall} disabled={busy || sp.active !== null}
        title={`Call ${phone} from the Kavanii sales number`}>
        {busy ? 'Calling…' : `${label} ${phone}`}
      </button>
      {sp.active && sp.active.callRecordId && (
        <a href={`#/calls/${sp.active.callRecordId}`} className="small">
          On a call: open the softphone
        </a>
      )}
      {error && (
        <span className="cc-inline-error" role="alert">
          {error}
        </span>
      )}
    </span>
  );
}
