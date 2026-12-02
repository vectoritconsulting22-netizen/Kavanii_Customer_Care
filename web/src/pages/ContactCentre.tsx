import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { errorMessage, formatDate, type Me } from '../api';
import {
  callOutcomeLabels,
  callsApi,
  callStateLabels,
  callStateTone,
  formatDuration,
  otherParty,
  type CallbackRow,
  type CallFilters,
  type CallOutcome,
  type CallPage,
  type CallRow,
  type ContactCentreStatus,
  type LiveCalls,
  type ScreenPop,
  type StaffOption,
  type Verification,
} from './contactCentreApi';
import { softphone, useSoftphone } from './contactCentreSoftphone';
import './contactCentre.css';

const guidShape = /^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$/i;

/**
 * Contact centre (#/calls, #/calls/<callId>): the browser softphone on the left (incoming calls, queues, hold, mute,
 * transfer), the caller's customer panel in the middle (screen pop, Verify caller, Ticket from this call, outcome), and
 * call history, call-backs and missed calls below.
 */
export function ContactCentrePage({ me, subPath }: { me: Me; subPath: string }) {
  const [status, setStatus] = useState<ContactCentreStatus | null>(null);
  const [live, setLive] = useState<LiveCalls | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [historyKey, setHistoryKey] = useState(0);
  const first = subPath.split('/')[0];
  const selectedId = guidShape.test(first) ? first : null;
  const sp = useSoftphone();

  const select = (id: string | null) => {
    window.location.hash = id ? `#/calls/${id}` : '#/calls';
  };

  const loadLive = useCallback(() => {
    callsApi
      .live()
      .then((l) => {
        setLive(l);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);

  useEffect(() => {
    callsApi.status().then(setStatus).catch((e) => setError(errorMessage(e)));
    loadLive();
    const timer = window.setInterval(loadLive, 4000);
    return () => window.clearInterval(timer);
  }, [loadLive]);

  // When a call connects in the browser, show the caller's panel.
  const myCall = live?.mine[0] ?? null;
  const lastMine = useRef<string | null>(null);
  useEffect(() => {
    if (myCall && myCall.id !== lastMine.current) {
      lastMine.current = myCall.id;
      if (myCall.id !== selectedId) select(myCall.id);
    }
  }, [myCall, selectedId]);

  const refreshAll = () => {
    loadLive();
    setHistoryKey((k) => k + 1);
  };

  const configured = status?.configured ?? false;

  return (
    <>
      <h1>Contact centre</h1>
      <p className="cc-note" role="note">
        Browser softphone (Twilio Voice). Caller ID never counts as identity: a number match only suggests who might be
        calling. Verify the caller before discussing or changing their account, and never take patient details on a call.
      </p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}

      {status && !configured && <NotConnected status={status} />}

      {status && configured && (
        <div className="cc-top">
          <PresenceToggle current={live?.myPresence ?? 'away'} onChanged={loadLive} />
          <p className="muted small" role="status">
            {status.open ? 'Within support hours' : 'Outside support hours'} ({status.hoursText}).{' '}
            {live ? `${live.agentsAvailable} available to take calls.` : ''}
            {status.recordCalls ? ' Calls are recorded, with an announcement.' : ' Calls aren’t recorded.'}
            {status.aiFirst && status.aiConfigured ? ' The AI agent answers support calls first.' : ''}
          </p>
          <SoftphoneSwitch />
        </div>
      )}

      {live && live.missed.length > 0 && (
        <p className="cc-missed-banner" role="status">
          {live.missed.length === 1 ? '1 missed call' : `${live.missed.length} missed calls`} to follow up.{' '}
          <a href="#/calls" onClick={() => document.getElementById('cc-missed')?.scrollIntoView()}>
            See missed calls
          </a>
        </p>
      )}

      <div className="cc-grid">
        {configured && status && (
          <SoftphonePanel status={status} live={live} selectedId={selectedId} onSelect={select} onChanged={refreshAll} />
        )}
        <section className="cc-customer" aria-label="Caller">
          {selectedId ? (
            <CustomerPanel key={selectedId} callId={selectedId} onChanged={refreshAll} active={sp.active?.callRecordId === selectedId} />
          ) : (
            <div className="card">
              <h2>Caller</h2>
              <p className="muted">Choose a call to see who might be calling, their tickets and known issues.</p>
            </div>
          )}
        </section>
      </div>

      <Lists me={me} live={live} historyKey={historyKey} onSelect={select} onChanged={refreshAll} />
    </>
  );
}

// ---------- Not connected ----------

function NotConnected({ status }: { status: ContactCentreStatus }) {
  return (
    <div className="card cc-not-connected" role="status">
      <h2>Twilio isn’t connected</h2>
      <p>
        The softphone, queues and inbound routing start working once these settings are added on the server (environment
        variables such as <code>Twilio__AccountSid</code>, or a secret store). Call history below still works.
      </p>
      <ul>
        {status.missing.map((m) => (
          <li key={m}>
            <code>{m}</code>
          </li>
        ))}
      </ul>
      <p className="small muted">
        Optional: <code>Twilio:SalesNumber</code> (caller ID for sales calls), <code>Twilio:RecordCalls</code> and{' '}
        <code>Twilio:Transcribe</code> (off by default), <code>ContactCentre:AiFirst</code>. In Twilio, point the support
        number’s Voice URL at <code>/webhooks/twilio/voice</code> and the TwiML App’s Voice URL at{' '}
        <code>/webhooks/twilio/client</code>, with status callbacks to <code>/webhooks/twilio/status</code>.
      </p>
    </div>
  );
}

// ---------- Presence and softphone switch ----------

function PresenceToggle({ current, onChanged }: { current: 'available' | 'away'; onChanged: () => void }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // While available, check in every minute so the desk knows this person is still here.
  useEffect(() => {
    if (current !== 'available') return;
    const timer = window.setInterval(() => {
      callsApi.presence('available').catch(() => undefined);
    }, 60000);
    return () => window.clearInterval(timer);
  }, [current]);

  const change = (next: 'available' | 'away') => {
    setBusy(true);
    callsApi
      .presence(next)
      .then(() => {
        setError(null);
        onChanged();
      })
      .catch((e) => setError(errorMessage(e)))
      .finally(() => setBusy(false));
  };

  return (
    <div className="cc-presence" role="group" aria-label="Availability for calls">
      <span className={`badge ${current === 'available' ? 'ok' : 'warn'}`}>
        {current === 'available' ? 'Available' : 'Away'}
      </span>
      <button type="button" className="secondary" disabled={busy}
        onClick={() => change(current === 'available' ? 'away' : 'available')}>
        {current === 'available' ? 'Set away' : 'Set available'}
      </button>
      {error && <span className="cc-inline-error">{error}</span>}
    </div>
  );
}

function SoftphoneSwitch() {
  const sp = useSoftphone();
  return (
    <div className="cc-presence">
      <span className={`badge ${sp.status === 'ready' ? 'ok' : sp.status === 'error' ? 'bad' : 'warn'}`}>
        Softphone: {sp.status === 'ready' ? 'ready' : sp.status === 'starting' ? 'starting…' : sp.status === 'error' ? 'problem' : 'off'}
      </span>
      {sp.status !== 'ready' ? (
        <button type="button" className="primary" disabled={sp.status === 'starting'} onClick={() => void softphone.start()}>
          Start softphone
        </button>
      ) : (
        <button type="button" className="secondary" disabled={sp.active !== null} onClick={() => softphone.stop()}>
          Stop softphone
        </button>
      )}
      {sp.error && <span className="cc-inline-error">{sp.error}</span>}
    </div>
  );
}

// ---------- Softphone panel ----------

function useTimer(since: number | null): string {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (since === null) return;
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, [since]);
  return since === null ? '' : formatDuration(Math.max(0, Math.floor((now - since) / 1000)));
}

function callerLabel(c: CallRow): string {
  return c.customerName ? `${c.customerName} (${c.matchLabel ?? 'matched by number, not verified'})` : 'Unknown caller';
}

function SoftphonePanel({
  status,
  live,
  selectedId,
  onSelect,
  onChanged,
}: {
  status: ContactCentreStatus;
  live: LiveCalls | null;
  selectedId: string | null;
  onSelect: (id: string) => void;
  onChanged: () => void;
}) {
  const sp = useSoftphone();
  const timer = useTimer(sp.active?.startedAt ?? null);
  const [error, setError] = useState<string | null>(null);
  const [transferOpen, setTransferOpen] = useState(false);
  const [dialNumber, setDialNumber] = useState('');
  const myCall = live?.mine.find((c) => !c.onHold) ?? null;
  const held = live?.mine.filter((c) => c.onHold) ?? [];
  const incoming = live?.incoming ?? [];

  const act = async (fn: () => Promise<unknown>) => {
    setError(null);
    try {
      await fn();
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    }
  };

  const answer = (c: CallRow) =>
    act(async () => {
      onSelect(c.id);
      await softphone.takeFromQueue(`queue:${c.queue}`, callerLabel(c), c.id);
    });

  const dial = (e: FormEvent) => {
    e.preventDefault();
    if (!dialNumber.trim()) return;
    void act(async () => {
      const d = await callsApi.dial(dialNumber.trim());
      onSelect(d.callId);
      await softphone.dial(d.to, d.callId, dialNumber.trim());
      setDialNumber('');
    });
  };

  return (
    <section className="cc-phone" aria-label="Softphone">
      {sp.ringing && (
        <div className="cc-incoming" role="alert">
          <p className="cc-incoming-title">Incoming transferred call</p>
          <p>{sp.ringing.from}</p>
          <div className="cc-actions">
            <button type="button" className="primary" onClick={() => softphone.acceptRinging()}>
              Answer
            </button>
            <button type="button" className="secondary" onClick={() => softphone.rejectRinging()}>
              Decline
            </button>
          </div>
        </div>
      )}

      {incoming.length > 0 && !sp.active && (
        <div className="cc-incoming" role="alert" aria-live="assertive">
          <p className="cc-incoming-title">Incoming call{incoming.length > 1 ? `s (${incoming.length})` : ''}</p>
          <ul className="cc-incoming-list">
            {incoming.slice(0, 5).map((c) => (
              <li key={c.id} className={c.id === selectedId ? 'selected' : undefined}>
                <button type="button" className="cc-link" onClick={() => onSelect(c.id)}>
                  <strong>{c.fromDisplay}</strong>
                </button>
                <span className="cc-caller">{callerLabel(c)}</span>
                <span className="small">
                  {c.handler === 'ai' ? 'With the AI agent' : `${c.queue} queue`} · waiting since {formatDate(c.startedUtc)}
                </span>
                <div className="cc-actions">
                  <button type="button" className="primary" disabled={sp.status === 'starting'}
                    title="Takes the next caller waiting in this queue" onClick={() => void answer(c)}>
                    Answer
                  </button>
                  {status.aiConfigured && c.handler !== 'ai' && (
                    <button type="button" className="secondary" onClick={() => void act(() => callsApi.toAi(c.id))}>
                      Send to AI agent
                    </button>
                  )}
                </div>
              </li>
            ))}
          </ul>
        </div>
      )}

      <div className="cc-queues" aria-label="Queues">
        {(live?.queues ?? []).map((q) => (
          <span key={q.name} className={`badge ${q.waiting > 0 ? 'warn' : 'ok'}`}>
            {q.name === 'support' ? 'Support' : 'Sales'} queue: {q.waiting} waiting
          </span>
        ))}
      </div>

      {sp.active && (
        <div className="cc-active">
          <p className="cc-incoming-title">
            {sp.active.direction === 'outgoing' ? 'Calling' : 'On a call'} · {timer}
          </p>
          <p>{myCall ? `${otherParty(myCall)}: ${callerLabel(myCall)}` : sp.active.label}</p>
          <div className="cc-actions" role="group" aria-label="Call controls">
            <button type="button" className="secondary" disabled={!myCall || myCall.direction !== 'inbound'}
              onClick={() => myCall && void act(() => callsApi.hold(myCall.id, true))}>
              Hold
            </button>
            <button type="button" className="secondary" aria-pressed={sp.active.muted} onClick={() => softphone.toggleMute()}>
              {sp.active.muted ? 'Unmute' : 'Mute'}
            </button>
            <button type="button" className="secondary" disabled={!myCall || myCall.direction !== 'inbound'}
              aria-expanded={transferOpen} onClick={() => setTransferOpen((o) => !o)}>
              Transfer
            </button>
            <span className={`badge ${status.recordCalls ? 'bad' : 'neutral'}`} title="Set on the server (Twilio:RecordCalls)">
              {status.recordCalls ? 'Recording' : 'Not recording'}
            </span>
            <button type="button" className="cc-hangup" onClick={() => softphone.hangUp()}>
              Hang up
            </button>
          </div>
          {transferOpen && myCall && (
            <TransferForm callId={myCall.id} onDone={() => { setTransferOpen(false); onChanged(); }} />
          )}
        </div>
      )}

      {held.length > 0 && (
        <div className="cc-held">
          {held.map((c) => (
            <p key={c.id}>
              On hold: {c.fromDisplay} {c.customerName ? `(${c.customerName})` : ''}{' '}
              <button type="button" className="secondary" disabled={sp.active !== null}
                onClick={() => void act(() => softphone.takeFromQueue(`queue:hold_${c.id.replace(/-/g, '')}`, callerLabel(c), c.id))}>
                Take back
              </button>
            </p>
          ))}
        </div>
      )}

      <form className="cc-dial" onSubmit={dial}>
        <label htmlFor="cc-dial-number">Call a number</label>
        <div className="cc-actions">
          <input id="cc-dial-number" type="tel" inputMode="tel" autoComplete="off" placeholder="0412 345 678"
            value={dialNumber} onChange={(e) => setDialNumber(e.target.value)} disabled={sp.active !== null} />
          <button type="submit" className="primary" disabled={sp.active !== null || !dialNumber.trim()}>
            Call
          </button>
        </div>
        <p className="small muted">Caller ID: {status.salesNumber ?? status.supportNumber}</p>
      </form>

      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}

function TransferForm({ callId, onDone }: { callId: string; onDone: () => void }) {
  const [agents, setAgents] = useState<StaffOption[]>([]);
  const [target, setTarget] = useState('queue:support');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    callsApi.agents().then((r) => setAgents(r.items)).catch((e) => setError(errorMessage(e)));
  }, []);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    const body = target.startsWith('queue:') ? { queue: target.slice(6) } : { staffId: target };
    callsApi
      .transfer(callId, body)
      .then(() => {
        softphone.hangUp();
        onDone();
      })
      .catch((err) => setError(errorMessage(err)))
      .finally(() => setBusy(false));
  };

  return (
    <form className="cc-transfer" onSubmit={submit}>
      <label htmlFor="cc-transfer-target">Transfer to</label>
      <select id="cc-transfer-target" value={target} onChange={(e) => setTarget(e.target.value)}>
        <option value="queue:support">Support queue</option>
        <option value="queue:sales">Sales queue</option>
        {agents.map((a) => (
          <option key={a.id} value={a.id}>
            {a.name} ({a.role}{a.available ? ', available' : ', away'})
          </option>
        ))}
      </select>
      <button type="submit" className="primary" disabled={busy}>
        Transfer
      </button>
      {error && <span className="cc-inline-error">{error}</span>}
    </form>
  );
}

// ---------- Customer panel (screen pop) ----------

function CustomerPanel({ callId, onChanged, active }: { callId: string; onChanged: () => void; active: boolean }) {
  const [pop, setPop] = useState<ScreenPop | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    callsApi
      .pop(callId)
      .then((p) => {
        setPop(p);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [callId]);

  useEffect(() => {
    load();
    if (!active) return;
    const timer = window.setInterval(load, 10000);
    return () => window.clearInterval(timer);
  }, [load, active]);

  const changed = () => {
    load();
    onChanged();
  };

  if (error) return <p className="error" role="alert">{error}</p>;
  if (!pop) return <p className="muted">Loading the caller…</p>;
  const c = pop.call;

  return (
    <div className="card cc-pop">
      <div className="cc-pop-head">
        <h2>{otherParty(c)}</h2>
        <span className={`badge ${callStateTone[c.state]}`}>{callStateLabels[c.state]}</span>
      </div>
      <p className={c.verified ? 'cc-verified' : 'cc-unverified'} role="status">
        {pop.matchNote}
      </p>

      {pop.matches.length === 0 ? (
        <p className="muted">No customer has a contact on this number.</p>
      ) : (
        pop.matches.map((m) => (
          <div key={m.accountId} className="cc-match">
            <p>
              <strong>{m.name}</strong> <span className="muted">({m.matchLabel})</span>
            </p>
            <dl className="facts">
              <dt>Org number</dt>
              <dd>{m.orgNumberText}</dd>
              <dt>Plan</dt>
              <dd>{m.planName ?? 'None'}</dd>
              <dt>Status</dt>
              <dd>{m.status}</dd>
              <dt>Owner</dt>
              <dd>{m.ownerName ?? 'Nobody assigned'}</dd>
              {m.contactName && (
                <>
                  <dt>Contact on this number</dt>
                  <dd>
                    {m.contactName} ({m.contactRole})
                  </dd>
                </>
              )}
            </dl>
            <div className="cc-actions">
              <a className="button secondary" href={m.link}>
                Open Customer 360
              </a>
            </div>
            <VerifyCaller callId={c.id} accountId={m.accountId}
              verification={pop.verifications.find((v) => v.accountId === m.accountId) ?? null} onChanged={changed} />
          </div>
        ))
      )}

      <TicketFromCallForm call={c} accounts={pop.matches} onChanged={changed} />

      <h3>Open tickets</h3>
      {pop.openTickets.length === 0 ? (
        <p className="muted small">None.</p>
      ) : (
        <ul className="cc-list">
          {pop.openTickets.map((t) => (
            <li key={t.id}>
              <a href={t.link}>{t.reference}</a> {t.subject} <span className="badge warn">{t.statusLabel}</span>
              {t.module && <span className="muted small"> · {t.module}</span>}
            </li>
          ))}
        </ul>
      )}

      <h3>Known incidents{pop.issuesForTheirModules ? ' for their modules' : ''}</h3>
      {pop.knownIssues.length === 0 ? (
        <p className="muted small">None active.</p>
      ) : (
        <ul className="cc-list">
          {pop.knownIssues.map((i) => (
            <li key={i.id}>
              <a href={`#/knowledge/${i.id}`}>{i.title}</a>
              {i.module && <span className="muted small"> · {i.module}</span>}
            </li>
          ))}
        </ul>
      )}

      <h3>Last interactions</h3>
      {pop.lastInteractions.length === 0 ? (
        <p className="muted small">None.</p>
      ) : (
        <ul className="cc-list">
          {pop.lastInteractions.map((i, n) => (
            <li key={n}>
              <span className="muted small">{formatDate(i.whenUtc)}</span>{' '}
              {i.link ? <a href={i.link}>{i.title}</a> : i.title}
              {i.detail && <span className="muted small"> · {i.detail}</span>}
            </li>
          ))}
        </ul>
      )}

      {pop.aiTurns.length > 0 && (
        <details className="cc-ai">
          <summary>AI agent conversation ({pop.aiTurns.length} turns)</summary>
          <ol>
            {pop.aiTurns.map((t, n) => (
              <li key={n}>
                <p>
                  <strong>Caller:</strong> {t.callerText}
                </p>
                <p>
                  <strong>AI agent:</strong> {t.agentText} <span className="muted small">({t.action}{t.reason ? `: ${t.reason}` : ''})</span>
                </p>
              </li>
            ))}
          </ol>
        </details>
      )}

      {c.aiSummary && (
        <div className="cc-summary">
          <h3>AI call summary</h3>
          <p className="small muted">Made from the transcript. Check it before relying on it.</p>
          <p className="cc-pre">{c.aiSummary}</p>
        </div>
      )}
      {c.recordingUrl && (
        <p className="small">
          Recording kept in Twilio ({c.recordingUrl.split('/').pop()}). Open it from the Twilio console.
        </p>
      )}

      <OutcomeForm call={c} onChanged={changed} />
    </div>
  );
}

function VerifyCaller({
  callId,
  accountId,
  verification,
  onChanged,
}: {
  callId: string;
  accountId: string;
  verification: Verification | null;
  onChanged: () => void;
}) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState(verification?.nameConfirmed ?? false);
  const [abn, setAbn] = useState('');
  const [code, setCode] = useState('');
  const [v, setV] = useState<Verification | null>(verification);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const run = async (fn: () => Promise<Verification>) => {
    setBusy(true);
    setError(null);
    try {
      const next = await fn();
      setV(next);
      if (next.verified) onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  if (v?.verified) return <p className="cc-verified">Caller verified on this call.</p>;
  if (!open)
    return (
      <button type="button" className="secondary" onClick={() => setOpen(true)}>
        Verify caller
      </button>
    );

  return (
    <div className="cc-verify">
      <h3>Verify caller</h3>
      <p className="small muted">All checks must pass. Never read out the ABN or the owner’s email.</p>
      <label className="cc-check">
        <input type="checkbox" checked={name} onChange={(e) => setName(e.target.checked)} /> They told me the name on the
        account
      </label>
      {!v?.abnUnavailable && (
        <label>
          Last 3 digits of the ABN (as they say it)
          <input inputMode="numeric" maxLength={3} value={abn} onChange={(e) => setAbn(e.target.value)} disabled={v?.abnConfirmed} />
        </label>
      )}
      {v?.abnUnavailable && <p className="small muted">Kavanii isn’t connected or has no ABN, so that check is skipped.</p>}
      {v?.abnConfirmed && <p className="small">ABN digits match.</p>}
      <div className="cc-actions">
        <button type="button" className="secondary" disabled={busy} onClick={() => void run(() => callsApi.verify(callId, accountId, name, abn))}>
          Save checks
        </button>
        <button type="button" className="secondary"
          disabled={busy || !v?.nameConfirmed || !(v.abnConfirmed || v.abnUnavailable)}
          onClick={() => void run(() => callsApi.sendCode(callId, accountId))}>
          {v?.codeSent ? 'Send a new code' : 'Email a code to the owner'}
        </button>
      </div>
      {v?.codeSent && (
        <form className="cc-actions" onSubmit={(e) => { e.preventDefault(); void run(() => callsApi.checkCode(callId, accountId, code)); }}>
          <label>
            Code sent to {v.codeSentTo} ({v.triesLeft} tries left)
            <input inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={code} onChange={(e) => setCode(e.target.value)} />
          </label>
          <button type="submit" className="primary" disabled={busy || code.length !== 6}>
            Check code
          </button>
        </form>
      )}
      {error && <p className="error" role="alert">{error}</p>}
    </div>
  );
}

function TicketFromCallForm({
  call,
  accounts,
  onChanged,
}: {
  call: CallRow;
  accounts: ScreenPop['matches'];
  onChanged: () => void;
}) {
  const [open, setOpen] = useState(false);
  const [module, setModule] = useState('');
  const [summary, setSummary] = useState('');
  const [accountId, setAccountId] = useState(call.accountId ?? (accounts.length === 1 ? accounts[0].accountId : ''));
  const [sendSms, setSendSms] = useState(true);
  const [result, setResult] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  if (call.ticketId)
    return (
      <p>
        Ticket from this call: <a href={`#/support/tickets/${call.ticketId}`}>{call.ticketRef}</a>
        {result && <span className="muted small"> · {result}</span>}
      </p>
    );
  if (!open)
    return (
      <button type="button" className="secondary" onClick={() => setOpen(true)}>
        Ticket from this call
      </button>
    );

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    callsApi
      .ticket(call.id, { accountId: accountId || undefined, module: module.trim() || undefined, summary, sendSms })
      .then((t) => {
        const sms = t.smsState === 'sent' ? 'reference texted to the caller'
          : t.smsState === 'failed' ? 'the SMS failed'
          : t.smsState === 'not-a-mobile' ? 'no SMS (not a mobile)'
          : t.smsState === 'not-connected' ? 'no SMS (Twilio isn’t connected)' : 'no SMS';
        setResult(`${t.reference} made${t.assigneeName ? `, assigned to ${t.assigneeName}` : ''}; ${sms}.`);
        onChanged();
      })
      .catch((err) => setError(errorMessage(err)))
      .finally(() => setBusy(false));
  };

  return (
    <form className="cc-ticket" onSubmit={submit}>
      <h3>Ticket from this call</h3>
      {accounts.length > 1 && (
        <label>
          Customer
          <select value={accountId} onChange={(e) => setAccountId(e.target.value)}>
            <option value="">Not linked</option>
            {accounts.map((a) => (
              <option key={a.accountId} value={a.accountId}>
                {a.name} ({a.orgNumberText})
              </option>
            ))}
          </select>
        </label>
      )}
      <label>
        Module
        <input value={module} onChange={(e) => setModule(e.target.value)} placeholder="Appointments" maxLength={100} />
      </label>
      <label>
        Summary (no patient details)
        <textarea value={summary} onChange={(e) => setSummary(e.target.value)} rows={4} maxLength={4000} required />
      </label>
      <label className="cc-check">
        <input type="checkbox" checked={sendSms} onChange={(e) => setSendSms(e.target.checked)} /> Text the ticket
        reference to the caller (mobiles only)
      </label>
      <button type="submit" className="primary" disabled={busy || !summary.trim()}>
        Make ticket
      </button>
      {error && <p className="error" role="alert">{error}</p>}
    </form>
  );
}

function OutcomeForm({ call, onChanged }: { call: CallRow; onChanged: () => void }) {
  const [outcome, setOutcome] = useState<CallOutcome | ''>(call.outcome ?? '');
  const [notes, setNotes] = useState(call.notes ?? '');
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!outcome) return;
    callsApi
      .outcome(call.id, outcome, notes)
      .then(() => {
        setSaved(true);
        setError(null);
        onChanged();
      })
      .catch((err) => setError(errorMessage(err)));
  };

  return (
    <form className="cc-outcome" onSubmit={submit}>
      <h3>Call outcome</h3>
      <label>
        Outcome
        <select value={outcome} onChange={(e) => { setOutcome(e.target.value as CallOutcome); setSaved(false); }}>
          <option value="">Choose…</option>
          {(Object.keys(callOutcomeLabels) as CallOutcome[]).map((o) => (
            <option key={o} value={o}>
              {callOutcomeLabels[o]}
            </option>
          ))}
        </select>
      </label>
      <label>
        Notes (no patient details)
        <textarea value={notes} onChange={(e) => { setNotes(e.target.value); setSaved(false); }} rows={3} maxLength={4000} />
      </label>
      <button type="submit" className="primary" disabled={!outcome}>
        Save outcome
      </button>
      {saved && <span className="small"> Saved.</span>}
      {error && <p className="error" role="alert">{error}</p>}
    </form>
  );
}

// ---------- History, call-backs, missed ----------

type Tab = 'history' | 'callbacks' | 'missed';

function Lists({
  me,
  live,
  historyKey,
  onSelect,
  onChanged,
}: {
  me: Me;
  live: LiveCalls | null;
  historyKey: number;
  onSelect: (id: string) => void;
  onChanged: () => void;
}) {
  const [tab, setTab] = useState<Tab>('history');
  const missed = live?.missed ?? [];
  return (
    <section className="cc-lists" id="cc-missed">
      <nav className="tabs" aria-label="Call lists">
        {(['history', 'callbacks', 'missed'] as Tab[]).map((t) => (
          <a key={t} href="#/calls" aria-current={tab === t ? 'page' : undefined}
            onClick={(e) => { e.preventDefault(); setTab(t); }}>
            {t === 'history' ? 'Call history' : t === 'callbacks' ? 'Call-backs to do' : `Missed calls${missed.length ? ` (${missed.length})` : ''}`}
          </a>
        ))}
      </nav>
      {tab === 'history' && <History key={historyKey} me={me} onSelect={onSelect} />}
      {tab === 'callbacks' && <Callbacks onChanged={onChanged} />}
      {tab === 'missed' && <Missed calls={missed} onSelect={onSelect} onChanged={onChanged} />}
    </section>
  );
}

function CallTable({ rows, onSelect }: { rows: CallRow[]; onSelect: (id: string) => void }) {
  if (rows.length === 0) return <p className="muted">No calls.</p>;
  return (
    <table>
      <thead>
        <tr>
          <th scope="col">When</th>
          <th scope="col">Number</th>
          <th scope="col">Customer</th>
          <th scope="col">State</th>
          <th scope="col">Outcome</th>
          <th scope="col">Staff</th>
          <th scope="col">Ticket</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((c) => (
          <tr key={c.id}>
            <td data-label="When">
              <button type="button" className="cc-link" onClick={() => onSelect(c.id)}>
                {formatDate(c.startedUtc)}
              </button>
              <span className="muted small"> {c.direction === 'inbound' ? 'in' : 'out'}{c.durationSeconds ? ` · ${formatDuration(c.durationSeconds)}` : ''}</span>
            </td>
            <td data-label="Number">{otherParty(c)}</td>
            <td data-label="Customer">
              {c.customerName ? (
                <>
                  {c.customerName} <span className="muted small">({c.verified ? 'verified' : c.matchLabel})</span>
                </>
              ) : (
                <span className="muted">Unknown</span>
              )}
            </td>
            <td data-label="State">
              <span className={`badge ${callStateTone[c.state]}`}>{callStateLabels[c.state]}</span>
            </td>
            <td data-label="Outcome">{c.outcome ? callOutcomeLabels[c.outcome] : <span className="muted">Not set</span>}</td>
            <td data-label="Staff">{c.staffName ?? (c.handler === 'ai' ? 'AI agent' : '')}</td>
            <td data-label="Ticket">{c.ticketId ? <a href={`#/support/tickets/${c.ticketId}`}>{c.ticketRef}</a> : ''}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function History({ me, onSelect }: { me: Me; onSelect: (id: string) => void }) {
  const [filters, setFilters] = useState<CallFilters>({ page: 1 });
  const [search, setSearch] = useState('');
  const [data, setData] = useState<CallPage | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    callsApi
      .list(filters)
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [filters]);

  const change = (patch: Partial<CallFilters>) => setFilters((f) => ({ ...f, ...patch, page: patch.page ?? 1 }));
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return (
    <>
      <form className="filters" onSubmit={(e) => { e.preventDefault(); change({ search }); }}>
        <label>
          Number or customer
          <input value={search} onChange={(e) => setSearch(e.target.value)} />
        </label>
        <label>
          Direction
          <select value={filters.direction ?? ''} onChange={(e) => change({ direction: e.target.value || undefined })}>
            <option value="">Any</option>
            <option value="inbound">Incoming</option>
            <option value="outbound">Outgoing</option>
          </select>
        </label>
        <label>
          State
          <select value={filters.state ?? ''} onChange={(e) => change({ state: e.target.value || undefined })}>
            <option value="">Any</option>
            {Object.entries(callStateLabels).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </select>
        </label>
        <label>
          Outcome
          <select value={filters.outcome ?? ''} onChange={(e) => change({ outcome: e.target.value || undefined })}>
            <option value="">Any</option>
            <option value="none">Not set</option>
            {Object.entries(callOutcomeLabels).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </select>
        </label>
        <label className="cc-check">
          <input type="checkbox" checked={filters.mine ?? false} onChange={(e) => change({ mine: e.target.checked })} /> Only
          mine ({me.name})
        </label>
        <button type="submit" className="secondary">
          Search
        </button>
      </form>
      {error && <p className="error" role="alert">{error}</p>}
      {data && <CallTable rows={data.items} onSelect={onSelect} />}
      {data && pages > 1 && (
        <p className="pager">
          <button type="button" className="secondary" disabled={(filters.page ?? 1) <= 1}
            onClick={() => change({ page: (filters.page ?? 1) - 1 })}>
            Previous
          </button>{' '}
          Page {filters.page ?? 1} of {pages}{' '}
          <button type="button" className="secondary" disabled={(filters.page ?? 1) >= pages}
            onClick={() => change({ page: (filters.page ?? 1) + 1 })}>
            Next
          </button>
        </p>
      )}
    </>
  );
}

function Callbacks({ onChanged }: { onChanged: () => void }) {
  const [rows, setRows] = useState<CallbackRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const sp = useSoftphone();

  const load = useCallback(() => {
    callsApi
      .callbacks('open')
      .then((r) => setRows(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, []);
  useEffect(load, [load]);

  const call = async (c: CallbackRow) => {
    try {
      const d = await callsApi.dial(c.phone);
      await softphone.dial(d.to, d.callId, `${c.name} (${c.phone})`);
      window.location.hash = `#/calls/${d.callId}`;
    } catch (e) {
      setError(errorMessage(e));
    }
  };

  const done = (c: CallbackRow) =>
    callsApi
      .callbackDone(c.id)
      .then(() => {
        load();
        onChanged();
      })
      .catch((e) => setError(errorMessage(e)));

  if (error) return <p className="error" role="alert">{error}</p>;
  if (!rows) return <p className="muted">Loading…</p>;
  if (rows.length === 0) return <p className="muted">No call-backs to do.</p>;
  return (
    <ul className="cc-list cc-callbacks">
      {rows.map((c) => (
        <li key={c.id}>
          <p>
            <strong>{c.name}</strong> {c.phone} · <a href={`#/support/tickets/${c.ticketId}`}>{c.ticketRef}</a>
            <span className="muted small"> · {c.preferredTime ?? 'Any time'} · asked {formatDate(c.createdUtc)} by {c.requestedBy}</span>
          </p>
          {c.note && <p className="small">{c.note}</p>}
          <div className="cc-actions">
            {c.phoneE164 && (
              <button type="button" className="primary" disabled={sp.active !== null} onClick={() => void call(c)}>
                Call back
              </button>
            )}
            <button type="button" className="secondary" onClick={() => void done(c)}>
              Mark done
            </button>
          </div>
        </li>
      ))}
    </ul>
  );
}

function Missed({ calls, onSelect, onChanged }: { calls: CallRow[]; onSelect: (id: string) => void; onChanged: () => void }) {
  const [error, setError] = useState<string | null>(null);
  if (calls.length === 0) return <p className="muted">No missed calls to follow up.</p>;
  return (
    <>
      {error && <p className="error" role="alert">{error}</p>}
      <ul className="cc-list cc-callbacks">
        {calls.map((c) => (
          <li key={c.id}>
            <p>
              <button type="button" className="cc-link" onClick={() => onSelect(c.id)}>
                <strong>{c.fromDisplay}</strong>
              </button>{' '}
              {callerLabel(c)} <span className={`badge ${callStateTone[c.state]}`}>{callStateLabels[c.state]}</span>
              <span className="muted small"> · {formatDate(c.startedUtc)}</span>
            </p>
            <div className="cc-actions">
              <button type="button" className="secondary" onClick={() => onSelect(c.id)}>
                Open
              </button>
              <button type="button" className="secondary"
                onClick={() => callsApi.seen(c.id).then(onChanged).catch((e) => setError(errorMessage(e)))}>
                Dismiss
              </button>
            </div>
          </li>
        ))}
      </ul>
    </>
  );
}
