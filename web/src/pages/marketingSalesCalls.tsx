// Leads & prospects → AI sales calls: the compliance sign-off (calling is locked until an admin completes it), campaigns
// of leads for the AI to call one at a time, Do Not Call Register washing, and what each call came to.
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate } from '../api';
import {
  callNextSalesCampaign,
  createSalesCampaign,
  enrolSalesCampaign,
  getSalesCalls,
  getSalesTargets,
  revokeSalesCalls,
  signOffSalesCalls,
  updateSalesCampaign,
  washSalesCampaign,
  type SalesCampaign,
  type SalesOverview,
  type SalesTargetRow,
  type SignOffKey,
} from './salesCallsApi';
import { EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import './marketingSalesCalls.css';

const modeLabels: Record<SalesOverview['mode'], string> = {
  advisory: 'Advisory: nothing dials',
  approval: 'Approval: a person presses Call next',
  autopilot: 'Autopilot: dials on its own, one at a time',
};

const stateLabels: Record<SalesTargetRow['state'], string> = {
  pending: 'Waiting',
  calling: 'Calling now',
  done: 'Done',
  blocked: 'Blocked',
  exhausted: 'No answer after every attempt',
};

const label = (s: string) => s.replace(/-/g, ' ');

export function SalesCallsTab() {
  const { data, error, reload } = useLoad(getSalesCalls, []);
  const [notice, setNotice] = useState<string | null>(null);
  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={5} variant="cards" label="Loading AI sales calls…" />;
  const locked = !data.signOff.active;

  return (
    <div className="sc">
      <section className="card sc-status" aria-labelledby="sc-status-title">
        <h2 id="sc-status-title">
          AI sales calls{' '}
          {locked ? (
            <span className="badge bad">Locked until sign-off</span>
          ) : (
            <span className="badge ok">Signed off</span>
          )}
        </h2>
        {locked && <p className="sc-locked">{data.signOff.locked}</p>}
        <ul className="sc-facts small">
          <li>
            <span className="muted">Mode</span> {modeLabels[data.mode]}{' '}
            <a href="#/marketing/automation">(change in Automation)</a>
          </li>
          <li>
            <span className="muted">Switch</span> {data.switchOn ? 'On' : 'Off (ContactCentre:AiOutboundEnabled)'}
          </li>
          <li>
            <span className="muted">Emergency stop</span> {data.outboundStopped ? 'Outbound stopped' : 'Not stopped'}
          </li>
          <li>
            <span className="muted">Twilio</span> {data.twilioConnected ? 'Connected' : 'Not connected'}
            {' · '}
            <span className="muted">AI</span>{' '}
            {data.aiConnected ? 'Connected (Australian-hosted route)' : 'Not connected'}
          </li>
          <li>
            <span className="muted">Do Not Call Register</span>{' '}
            {data.dncr.configured
              ? `${data.dncr.current} numbers washed in the last 30 days, ${data.dncr.registered} on the Register`
              : 'Wash service not set up'}
          </li>
        </ul>
        <p className="small muted">{data.dncr.policy}</p>
        {data.live && <p className="notice small">A call is in progress.</p>}
      </section>

      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}

      <SignOffCard data={data} onDone={reload} />
      <CampaignsCard data={data} locked={locked} onChange={reload} onNotice={setNotice} />
      <section className="card" aria-labelledby="sc-recent-title">
        <h2 id="sc-recent-title">Recent calls</h2>
        {data.recent.length === 0 ? (
          <EmptyState
            icon="phone"
            title="No calls yet"
            text="Calls appear here with their outcome and the AI's summary."
          />
        ) : (
          <TargetTable rows={data.recent} />
        )}
      </section>
    </div>
  );
}

function SignOffCard({ data, onDone }: { data: SalesOverview; onDone: () => void }) {
  const s = data.signOff;
  const [checks, setChecks] = useState<Record<SignOffKey, boolean>>({
    spamAct: false,
    doNotCallRegisterAct: false,
    telemarketingStandard: false,
    callingHours: false,
    recordingNotice: false,
    scriptReviewed: false,
  });
  const [role, setRole] = useState('');
  const [notes, setNotes] = useState('');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const all = Object.values(checks).every(Boolean) && role.trim().length > 0;

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await signOffSalesCalls({
        ...checks,
        signerRole: role,
        notes,
        scriptVersion: s.scriptVersion,
      });
      onDone();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function revoke() {
    setBusy(true);
    setError(null);
    try {
      await revokeSalesCalls(reason);
      setReason('');
      onDone();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="sc-signoff-title">
      <h2 id="sc-signoff-title">Compliance sign-off</h2>
      {s.latest && (
        <p className="small">
          {s.latest.revokedUtc ? 'Last signed off' : 'Signed off'} by <strong>{s.latest.signedByName}</strong> (
          {s.latest.signerRole}) on {formatDate(s.latest.signedUtc)}, script {s.latest.scriptVersion}.
          {s.latest.revokedUtc &&
            ` Revoked by ${s.latest.revokedBy ?? 'staff'} on ${formatDate(s.latest.revokedUtc)}${
              s.latest.revokeReason ? `: ${s.latest.revokeReason}` : ''
            }.`}
          {s.latest.notes && <span className="muted"> Notes: {s.latest.notes}</span>}
        </p>
      )}
      <details className="sc-script" open={!s.active}>
        <summary>The AI's script (version {s.scriptVersion})</summary>
        <ol className="small">
          {s.script.map((line) => (
            <li key={line.key}>
              <span className="muted">{label(line.key)}:</span> {line.text}
            </li>
          ))}
        </ol>
      </details>
      <ErrorText error={error} />
      {!s.active && s.canSignOff && (
        <form className="sc-signoff" onSubmit={submit}>
          <fieldset>
            <legend>I have reviewed</legend>
            {s.items.map((item) => (
              <label key={item.key} className="sc-check">
                <input
                  type="checkbox"
                  checked={checks[item.key]}
                  onChange={(e) => setChecks({ ...checks, [item.key]: e.target.checked })}
                />
                <span>
                  <strong>{item.label}</strong>
                  <span className="small muted"> {item.help}</span>
                </span>
              </label>
            ))}
          </fieldset>
          <div className="row">
            <div className="field inline">
              <label htmlFor="sc-role">Your role or title</label>
              <input id="sc-role" value={role} onChange={(e) => setRole(e.target.value)} maxLength={100} required />
            </div>
            <div className="field inline grow">
              <label htmlFor="sc-notes">Notes (optional)</label>
              <input id="sc-notes" value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={2000} />
            </div>
          </div>
          <button type="submit" className="primary" disabled={!all || busy}>
            Sign off AI sales calls
          </button>
        </form>
      )}
      {!s.active && !s.canSignOff && (
        <p className="small muted">
          An admin (marketing oversight) must complete the sign-off before any campaign dials.
        </p>
      )}
      {s.active && s.canSignOff && (
        <div className="row">
          <div className="field inline grow">
            <label htmlFor="sc-revoke">Reason to revoke</label>
            <input id="sc-revoke" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} />
          </div>
          <button type="button" className="secondary" disabled={busy} onClick={revoke}>
            Revoke sign-off (locks calling now)
          </button>
        </div>
      )}
    </section>
  );
}

function CampaignsCard({
  data,
  locked,
  onChange,
  onNotice,
}: {
  data: SalesOverview;
  locked: boolean;
  onChange: () => void;
  onNotice: (text: string | null) => void;
}) {
  const [name, setName] = useState('');
  const [statuses, setStatuses] = useState<string[]>(['interested', 'follow-up']);
  const [attempts, setAttempts] = useState(2);
  const [hours, setHours] = useState(24);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);

  async function run<T>(work: () => Promise<T>, done: (r: T) => string) {
    setBusy(true);
    setError(null);
    onNotice(null);
    try {
      onNotice(done(await work()));
      onChange();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  function create(e: FormEvent) {
    e.preventDefault();
    void run(
      () =>
        createSalesCampaign({
          name,
          leadStatuses: statuses,
          maxAttempts: attempts,
          retryHours: hours,
        }),
      (r) => {
        setName('');
        return `Campaign created with ${r.enrolled} leads. It starts as a draft.`;
      },
    );
  }

  const canDial = !locked && data.mode !== 'advisory';

  return (
    <section className="card" aria-labelledby="sc-campaigns-title">
      <h2 id="sc-campaigns-title">Campaigns</h2>
      <ErrorText error={error} />
      {data.campaigns.length === 0 ? (
        <EmptyState icon="phone" title="No campaigns" text="Create one below: choose which leads the AI should call." />
      ) : (
        <ul className="sc-campaigns">
          {data.campaigns.map((c) => (
            <li key={c.id} className="sc-campaign">
              <div className="sc-campaign-head">
                <strong>{c.name}</strong> <span className="badge neutral">{c.status}</span>
                <span className="small muted">
                  {c.leadStatuses.map(label).join(', ')} · up to {c.maxAttempts} attempts, {c.retryHours}h apart
                  {c.lastDialUtc && ` · last call ${formatDate(c.lastDialUtc)}`}
                </span>
              </div>
              <p className="small">
                {Object.entries(c.states)
                  .map(([k, v]) => `${stateLabels[k as SalesTargetRow['state']] ?? k}: ${v}`)
                  .join(' · ') || 'No leads yet.'}
                {Object.keys(c.outcomes).length > 0 && (
                  <span className="muted">
                    {' '}
                    (
                    {Object.entries(c.outcomes)
                      .map(([k, v]) => `${data.outcomeLabels[k] ?? k}: ${v}`)
                      .join(', ')}
                    )
                  </span>
                )}
              </p>
              <div className="row sc-actions">
                {c.status !== 'active' && c.status !== 'finished' && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy || locked}
                    title={locked ? 'Locked until sign-off' : undefined}
                    onClick={() =>
                      run(
                        () => updateSalesCampaign(c.id, { status: 'active' }),
                        () => 'Campaign active.',
                      )
                    }
                  >
                    Activate
                  </button>
                )}
                {c.status === 'active' && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() =>
                      run(
                        () => updateSalesCampaign(c.id, { status: 'paused' }),
                        () => 'Campaign paused.',
                      )
                    }
                  >
                    Pause
                  </button>
                )}
                {c.status !== 'finished' && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() =>
                      run(
                        () => enrolSalesCampaign(c.id),
                        (r) => `${r.enrolled} new leads added.`,
                      )
                    }
                  >
                    Add matching leads
                  </button>
                )}
                {data.dncr.configured && c.status !== 'finished' && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() =>
                      run(
                        () => washSalesCampaign(c.id),
                        (r) => `${r.washed} numbers washed; ${r.registered} on the Do Not Call Register.`,
                      )
                    }
                  >
                    Wash numbers
                  </button>
                )}
                {c.status === 'active' && (
                  <button
                    type="button"
                    className="primary"
                    disabled={busy || !canDial}
                    title={
                      locked
                        ? 'Locked until sign-off'
                        : data.mode === 'advisory'
                          ? 'Advisory mode: nothing dials'
                          : undefined
                    }
                    onClick={() =>
                      run(
                        () => callNextSalesCampaign(c.id),
                        () => 'Calling the next lead now.',
                      )
                    }
                  >
                    Call next
                  </button>
                )}
                {c.status !== 'finished' && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() =>
                      run(
                        () => updateSalesCampaign(c.id, { status: 'finished' }),
                        () => 'Campaign finished.',
                      )
                    }
                  >
                    Finish
                  </button>
                )}
                <button type="button" className="link" onClick={() => setOpen(open === c.id ? null : c.id)}>
                  {open === c.id ? 'Hide leads' : 'Show leads'}
                </button>
              </div>
              {open === c.id && <CampaignTargets campaign={c} />}
            </li>
          ))}
        </ul>
      )}

      <form className="sc-new" onSubmit={create}>
        <h3>New campaign</h3>
        <div className="row">
          <div className="field inline grow">
            <label htmlFor="sc-name">Name</label>
            <input id="sc-name" value={name} onChange={(e) => setName(e.target.value)} maxLength={200} required />
          </div>
          <div className="field inline">
            <label htmlFor="sc-attempts">Attempts per lead</label>
            <select id="sc-attempts" value={attempts} onChange={(e) => setAttempts(Number(e.target.value))}>
              {[1, 2, 3].map((n) => (
                <option key={n} value={n}>
                  {n}
                </option>
              ))}
            </select>
          </div>
          <div className="field inline">
            <label htmlFor="sc-hours">Hours between attempts</label>
            <input
              id="sc-hours"
              type="number"
              min={4}
              max={336}
              value={hours}
              onChange={(e) => setHours(Number(e.target.value))}
            />
          </div>
        </div>
        <fieldset className="sc-statuses">
          <legend>Lead statuses to call</legend>
          {data.callableStatuses.map((s) => (
            <label key={s} className="sc-check inline">
              <input
                type="checkbox"
                checked={statuses.includes(s)}
                onChange={(e) => setStatuses(e.target.checked ? [...statuses, s] : statuses.filter((x) => x !== s))}
              />{' '}
              {label(s)}
            </label>
          ))}
        </fieldset>
        <p className="small muted">
          Only leads with a phone number are added. Every call still needs recorded consent, no Do Not Call flag, the
          Register wash, and the person's calling hours.
        </p>
        <button type="submit" className="primary" disabled={busy || !name.trim() || statuses.length === 0}>
          Create campaign
        </button>
      </form>
    </section>
  );
}

function CampaignTargets({ campaign }: { campaign: SalesCampaign }) {
  const { data, error } = useLoad(() => getSalesTargets(campaign.id), [campaign.id]);
  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={3} variant="table" label="Loading leads…" />;
  if (data.length === 0) return <p className="small muted">No leads in this campaign.</p>;
  return <TargetTable rows={data} />;
}

function TargetTable({ rows }: { rows: SalesTargetRow[] }) {
  return (
    <div className="sc-table-wrap">
      <table className="sc-table">
        <thead>
          <tr>
            <th scope="col">Lead</th>
            <th scope="col">Where it is</th>
            <th scope="col">Do Not Call Register</th>
            <th scope="col">Outcome and summary</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id}>
              <td>
                <a href={`#/marketing/leads/${r.leadId}`}>{r.lead}</a>
                <div className="small muted">
                  {r.contactName ?? ''} {r.leadState ? `· ${r.leadState}` : ''} · {label(r.leadStatus)}
                  {r.doNotCall ? ' · Do Not Call' : r.consent ? ' · consent recorded' : ' · no call consent'}
                </div>
              </td>
              <td>
                {stateLabels[r.state] ?? r.state}
                <div className="small muted">
                  {r.attempts} attempt{r.attempts === 1 ? '' : 's'}
                  {r.lastAttemptUtc && `, last ${formatDate(r.lastAttemptUtc)}`}
                  {r.nextAttemptUtc && `, next ${formatDate(r.nextAttemptUtc)}`}
                </div>
                {r.blockedReason && <div className="small sc-why">{r.blockedReason}</div>}
              </td>
              <td>
                {r.wash}
                {r.washExpiresUtc && r.wash !== 'not washed' && (
                  <div className="small muted">valid to {formatDate(r.washExpiresUtc)}</div>
                )}
              </td>
              <td>
                {r.outcome ? <strong>{r.outcomeLabel}</strong> : <span className="muted">—</span>}
                {r.summary && <p className="small">{r.summary}</p>}
                {r.answers && (
                  <details className="small">
                    <summary>Answers</summary>
                    <pre className="sc-answers">{r.answers}</pre>
                  </details>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
