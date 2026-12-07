import { useEffect, useState, type FormEvent } from 'react';
import { api, can, errorMessage, formatDate, P, type Me } from '../api';
import { EmptyState, FilterChips, Pager, SearchBox, SkeletonRows, useDebounced } from './coreUi';

// ---------- Shapes (Notices/NoticeEndpoints.cs) ----------

export interface NoticeTemplate {
  version: number;
  title: string;
  message: string;
  link: string;
  createdBy: string;
  createdUtc: string;
}

export interface NoticeRule {
  trigger: string;
  name: string;
  when: string;
  enabled: boolean;
  severity: 'info' | 'warning' | 'critical';
  channels: string[];
  days: number | null;
  daysLabel: string | null;
  manual: boolean;
  templateVersion: number;
  template: NoticeTemplate;
  versions: number;
  updatedBy: string;
  updatedUtc: string;
}

interface NoticeDelivery {
  channel: string;
  userId: string | null;
  address: string | null;
  status: string;
  detail: string | null;
  attempts: number;
  updatedUtc: string;
}

interface NoticeSend {
  id: number;
  noticeId: string;
  accountId: string;
  practiceName: string;
  trigger: string;
  triggerName: string;
  severity: string;
  channels: string[];
  templateVersion: number;
  title: string;
  message: string;
  route: string | null;
  status: string;
  statusLabel: string;
  attempts: number;
  nextAttemptUtc: string | null;
  sentUtc: string | null;
  lastError: string | null;
  createdBy: string;
  createdUtc: string;
  canResend: boolean;
  deliveries: NoticeDelivery[];
}

interface NoticeSendPage {
  items: NoticeSend[];
  total: number;
  page: number;
  pageSize: number;
}

interface NoticePreview {
  title: string;
  message: string;
  link: string;
  problem: string | null;
}

const channelLabels: Record<string, string> = { bell: 'Bell', email: 'Email', sms: 'Text (SMS)' };
const severityLabels: Record<string, string> = { info: 'Info', warning: 'Warning', critical: 'Critical' };
const placeholders = ['{practiceName}', '{planName}', '{amount}', '{oldAmount}', '{date}', '{link}'];

function statusTone(status: string): string {
  if (status === 'sent') return 'ok';
  if (status === 'failed') return 'bad';
  if (status === 'retrying' || status === 'pending') return 'warn';
  return 'neutral';
}

export function NoticesView({ me }: { me: Me }) {
  const [tab, setTab] = useState<'log' | 'rules'>('log');
  return (
    <>
      <FilterChips
        label="Notices"
        value={tab}
        onChange={(v) => setTab(v as 'log' | 'rules')}
        options={[
          { value: 'log', label: 'What was sent' },
          { value: 'rules', label: 'Rules and wording' },
        ]}
      />
      {tab === 'log' ? <SendLog me={me} /> : <RulesEditor me={me} />}
    </>
  );
}

// ---------- Send log ----------

function SendLog({ me }: { me: Me }) {
  const canEdit = can(me, P.noticesEdit);
  const [status, setStatus] = useState('');
  const [trigger, setTrigger] = useState('');
  const [search, setSearch] = useState('');
  const term = useDebounced(search);
  const [page, setPage] = useState(1);
  const [rules, setRules] = useState<NoticeRule[]>([]);
  const [data, setData] = useState<NoticeSendPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [open, setOpen] = useState<number | null>(null);

  async function load() {
    const q = new URLSearchParams({ page: String(page) });
    if (status) q.set('status', status);
    if (trigger) q.set('trigger', trigger);
    if (term.trim()) q.set('search', term.trim());
    try {
      setData(await api<NoticeSendPage>(`/api/billing/notices/sends?${q}`));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    api<NoticeRule[]>('/api/billing/notices/rules').then(setRules).catch(() => setRules([]));
  }, []);

  useEffect(() => {
    void load();
  }, [status, trigger, term, page]);

  async function act(key: string, work: () => Promise<string>) {
    setBusy(key);
    setError(null);
    setMessage(null);
    try {
      setMessage(await work());
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return (
    <section className="card core-table-card" aria-labelledby="notice-log-heading" aria-busy={!data}>
      <div className="core-card-pad">
        <h2 id="notice-log-heading">What was sent</h2>
        <p className="muted small">
          Notices go through Kavanii to the practice owners (bell and email, and a text for critical ones). A practice with no owner in
          Kavanii gets an email at its billing email instead. Failed ones are tried again for two days.
        </p>
        <div className="core-toolbar">
          <SearchBox id="notice-search" label="Search notices" placeholder="Practice, title or notice id" value={search} onChange={setSearch} />
          <label>
            Notice{' '}
            <select
              value={trigger}
              onChange={(e) => {
                setTrigger(e.target.value);
                setPage(1);
              }}
            >
              <option value="">All notices</option>
              {rules.map((r) => (
                <option key={r.trigger} value={r.trigger}>
                  {r.name}
                </option>
              ))}
            </select>
          </label>
          {canEdit && (
            <button
              type="button"
              className="secondary"
              disabled={busy !== null}
              onClick={() => act('run', async () => (await api<{ message: string }>('/api/billing/notices/run', { method: 'POST' })).message)}
            >
              {busy === 'run' ? 'Checking…' : 'Check and send now'}
            </button>
          )}
        </div>
        <FilterChips
          label="Status"
          value={status}
          onChange={(v) => {
            setStatus(v);
            setPage(1);
          }}
          options={[
            { value: '', label: 'All' },
            { value: 'problem', label: 'Needs a look' },
            { value: 'sent', label: 'Sent' },
            { value: 'pending', label: 'Waiting to send' },
            { value: 'retrying', label: 'Trying again' },
            { value: 'failed', label: 'Not sent' },
            { value: 'held', label: 'Held back' },
          ]}
        />
        {message && (
          <p className="success" role="status">
            {message}
          </p>
        )}
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
      </div>
      {!data && !error && (
        <table className="responsive core-table" aria-label="Loading notices">
          <SkeletonRows columns={5} rows={4} />
        </table>
      )}
      {data && data.items.length === 0 && (
        <EmptyState icon="search" title="No notices here">
          <p>Notices show here once one is due for a practice.</p>
        </EmptyState>
      )}
      {data && data.items.length > 0 && (
        <table className="responsive core-table">
          <thead>
            <tr>
              <th scope="col">Made</th>
              <th scope="col">Practice</th>
              <th scope="col">Notice</th>
              <th scope="col">How it went</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {data.items.map((s) => (
              <tr key={s.id}>
                <td data-label="Made">{formatDate(s.createdUtc)}</td>
                <td data-label="Practice">
                  <a href={`#/billing/accounts/${s.accountId}`}>{s.practiceName}</a>
                </td>
                <td data-label="Notice">
                  {s.title}
                  <br />
                  <span className="muted small">
                    {s.triggerName} · {severityLabels[s.severity] ?? s.severity} · wording v{s.templateVersion}
                  </span>
                  {open === s.id && (
                    <div className="small">
                      <p>{s.message}</p>
                      <p className="muted">
                        Notice id {s.noticeId}. Made by {s.createdBy}.
                      </p>
                    </div>
                  )}
                </td>
                <td data-label="How it went">
                  <span className={`badge ${statusTone(s.status)}`}>{s.statusLabel}</span>
                  {s.route && <span className="muted small"> · {s.route === 'email' ? 'emailed directly' : 'through Kavanii'}</span>}
                  {s.nextAttemptUtc && s.status === 'retrying' && <span className="muted small"> · next try {formatDate(s.nextAttemptUtc)}</span>}
                  {s.lastError && <div className="muted small">{s.lastError}</div>}
                  {s.deliveries.length > 0 && (
                    <ul className="plain small">
                      {s.deliveries.map((d, i) => (
                        <li key={i}>
                          {channelLabels[d.channel] ?? d.channel}
                          {d.address ? ` to ${d.address}` : ''}: <span className={`badge ${statusTone(d.status)}`}>{d.status}</span>
                          {d.detail && <span className="muted"> {d.detail}</span>}
                        </li>
                      ))}
                    </ul>
                  )}
                </td>
                <td data-label="Actions">
                  <div className="row">
                    <button type="button" className="secondary small" onClick={() => setOpen(open === s.id ? null : s.id)}>
                      {open === s.id ? 'Hide message' : 'Show message'}
                    </button>
                    {s.route === 'kavanii' && (
                      <button
                        type="button"
                        className="secondary small"
                        disabled={busy !== null}
                        onClick={() =>
                          act(`refresh-${s.id}`, async () => {
                            await api(`/api/billing/notices/sends/${s.id}/refresh`, { method: 'POST' });
                            return 'Fetched the latest from Kavanii.';
                          })
                        }
                      >
                        Check again
                      </button>
                    )}
                    {canEdit && s.canResend && (
                      <button
                        type="button"
                        className="primary small"
                        disabled={busy !== null}
                        onClick={() =>
                          act(`resend-${s.id}`, async () => {
                            const r = await api<NoticeSend>(`/api/billing/notices/sends/${s.id}/resend`, { method: 'POST' });
                            return `Sent again. Now: ${r.statusLabel}.`;
                          })
                        }
                      >
                        {busy === `resend-${s.id}` ? 'Sending…' : 'Send again'}
                      </button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {data && pages > 1 && (
        <div className="core-card-pad">
          <Pager page={page} pages={pages} total={data.total} noun="notices" onPage={setPage} disabled={!data} />
        </div>
      )}
    </section>
  );
}

// ---------- Rules and wording ----------

function RulesEditor({ me }: { me: Me }) {
  const canEdit = can(me, P.noticesEdit);
  const [rules, setRules] = useState<NoticeRule[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  async function load() {
    try {
      setRules(await api<NoticeRule[]>('/api/billing/notices/rules'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  return (
    <section className="card core-table-card" aria-labelledby="notice-rules-heading">
      <div className="core-card-pad">
        <h2 id="notice-rules-heading">Rules and wording</h2>
        <p className="muted small">
          Turn each notice on or off, choose how it's sent and change its words. Text messages are only for critical notices. A change to
          the words makes a new version; each notice records the version it used. Only the Back Office sends these notices: Kavanii
          doesn't send its own.
        </p>
        {message && (
          <p className="success" role="status">
            {message}
          </p>
        )}
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
      </div>
      {!rules && !error && (
        <table className="responsive core-table" aria-label="Loading rules">
          <SkeletonRows columns={4} rows={6} />
        </table>
      )}
      {rules && (
        <table className="responsive core-table">
          <thead>
            <tr>
              <th scope="col">Notice</th>
              <th scope="col">On</th>
              <th scope="col">How</th>
              <th scope="col">Wording</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {rules.map((r) =>
              editing === r.trigger ? (
                <tr key={r.trigger}>
                  <td colSpan={5}>
                    <RuleForm
                      rule={r}
                      onCancel={() => setEditing(null)}
                      onSaved={async (text) => {
                        setEditing(null);
                        setMessage(text);
                        await load();
                      }}
                    />
                  </td>
                </tr>
              ) : (
                <tr key={r.trigger}>
                  <td data-label="Notice">
                    {r.name}
                    <br />
                    <span className="muted small">{r.when}</span>
                  </td>
                  <td data-label="On">
                    {r.manual ? (
                      <span className="muted small">Sent by staff</span>
                    ) : (
                      <span className={`badge ${r.enabled ? 'ok' : 'neutral'}`}>{r.enabled ? 'On' : 'Off'}</span>
                    )}
                  </td>
                  <td data-label="How">
                    {severityLabels[r.severity]} · {r.channels.map((c) => channelLabels[c] ?? c).join(', ')}
                    {r.daysLabel && r.days != null && (
                      <div className="muted small">
                        {r.daysLabel}: {r.days}
                      </div>
                    )}
                  </td>
                  <td data-label="Wording">
                    {r.template.title}
                    <br />
                    <span className="muted small">
                      Version {r.templateVersion} of {r.versions} · changed by {r.updatedBy}
                    </span>
                  </td>
                  <td data-label="Actions">
                    {canEdit && (
                      <button type="button" className="secondary small" onClick={() => setEditing(r.trigger)}>
                        Change
                      </button>
                    )}
                  </td>
                </tr>
              ),
            )}
          </tbody>
        </table>
      )}
    </section>
  );
}

function RuleForm({ rule, onCancel, onSaved }: { rule: NoticeRule; onCancel: () => void; onSaved: (message: string) => Promise<void> }) {
  const [enabled, setEnabled] = useState(rule.enabled);
  const [severity, setSeverity] = useState(rule.severity);
  const [channels, setChannels] = useState<string[]>(rule.channels);
  const [days, setDays] = useState(rule.days != null ? String(rule.days) : '');
  const [title, setTitle] = useState(rule.template.title);
  const [text, setText] = useState(rule.template.message);
  const [link, setLink] = useState(rule.template.link);
  const [preview, setPreview] = useState<NoticePreview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    const timer = setTimeout(() => {
      api<NoticePreview>('/api/billing/notices/preview', { method: 'POST', body: { trigger: rule.trigger, title, message: text, link } })
        .then(setPreview)
        .catch(() => setPreview(null));
    }, 300);
    return () => clearTimeout(timer);
  }, [title, text, link, rule.trigger]);

  function toggle(channel: string) {
    setChannels((old) => (old.includes(channel) ? old.filter((c) => c !== channel) : [...old, channel]));
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    if (channels.includes('sms') && severity !== 'critical') {
      setError('Text messages (SMS) are only for critical notices.');
      return;
    }
    const dayValue = rule.daysLabel ? (/^\d+$/.test(days.trim()) ? parseInt(days.trim(), 10) : null) : undefined;
    if (rule.daysLabel && dayValue == null) {
      setError('Enter a whole number of days.');
      return;
    }
    setBusy(true);
    try {
      await api(`/api/billing/notices/rules/${rule.trigger}`, {
        method: 'PUT',
        body: { enabled, severity, channels, days: dayValue ?? undefined },
      });
      const wordingChanged = title !== rule.template.title || text !== rule.template.message || link !== rule.template.link;
      if (wordingChanged)
        await api(`/api/billing/notices/rules/${rule.trigger}/templates`, { method: 'POST', body: { title, message: text, link } });
      await onSaved(wordingChanged ? `Saved "${rule.name}" with new wording.` : `Saved "${rule.name}".`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="stack" aria-label={`Change ${rule.name}`}>
      <h3>{rule.name}</h3>
      {!rule.manual && (
        <label className="checkbox">
          <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /> Send this notice
        </label>
      )}
      <label>
        How important{' '}
        <select value={severity} onChange={(e) => setSeverity(e.target.value as NoticeRule['severity'])}>
          <option value="info">Info</option>
          <option value="warning">Warning</option>
          <option value="critical">Critical (may also text)</option>
        </select>
      </label>
      <fieldset>
        <legend>Send by</legend>
        {['bell', 'email', 'sms'].map((c) => (
          <label key={c} className="checkbox">
            <input type="checkbox" checked={channels.includes(c)} disabled={c === 'sms' && severity !== 'critical'} onChange={() => toggle(c)} />{' '}
            {channelLabels[c]}
          </label>
        ))}
      </fieldset>
      {rule.daysLabel && (
        <label>
          {rule.daysLabel} <input inputMode="numeric" value={days} onChange={(e) => setDays(e.target.value)} size={4} />
        </label>
      )}
      <label>
        Title <input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={120} />
      </label>
      <label>
        Message <textarea value={text} onChange={(e) => setText(e.target.value)} rows={4} maxLength={1000} />
      </label>
      <label>
        Kavanii page to open <input value={link} onChange={(e) => setLink(e.target.value)} maxLength={200} />
      </label>
      <p className="muted small">You can use {placeholders.join(' ')}.</p>
      {preview && (
        <div className="notice" aria-live="polite">
          <strong>Preview:</strong> {preview.title}
          <br />
          {preview.message}
          {preview.problem && <p className="error">{preview.problem}</p>}
        </div>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}
