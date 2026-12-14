import { Fragment, useEffect, useState, type FormEvent } from 'react';
import { api, can, errorMessage, formatDate, P, type Me } from '../api';
import { BmFilterBar, BmHead, BmHelp, BmNotice, BmSelect, BmTiles, rowOpen, useStoredState, type TileSpec } from './billingMoneyUi';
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

type NoticeTab = 'log' | 'rules';

export function NoticesView({ me }: { me: Me }) {
  const [tab, setTab] = useStoredState<NoticeTab>('notices.tab', 'log');
  return (
    <div className="bm">
      <div className="bm-seg" role="group" aria-label="Notices">
        <button type="button" aria-pressed={tab === 'log'} onClick={() => setTab('log')}>
          What was sent
        </button>
        <button type="button" aria-pressed={tab === 'rules'} onClick={() => setTab('rules')}>
          Rules and wording
        </button>
      </div>
      {tab === 'log' ? <SendLog me={me} /> : <RulesEditor me={me} />}
    </div>
  );
}

// ---------- Send log ----------

const statusTiles: { value: string; label: string; note: string; tone: TileSpec['tone'] }[] = [
  { value: 'problem', label: 'Needs a look', note: 'Not sent or held back', tone: 'bad' },
  { value: 'retrying', label: 'Trying again', note: 'Tried for two days', tone: 'warn' },
  { value: 'pending', label: 'Waiting to send', note: 'Goes out shortly', tone: 'neutral' },
  { value: 'sent', label: 'Sent', note: 'Reached the practice', tone: 'ok' },
];

function SendLog({ me }: { me: Me }) {
  const canEdit = can(me, P.noticesEdit);
  const [status, setStatus] = useStoredState('notices.status', '');
  const [trigger, setTrigger] = useStoredState('notices.trigger', '');
  const [search, setSearch] = useStoredState('notices.search', '');
  const term = useDebounced(search);
  const [page, setPage] = useState(1);
  const [rules, setRules] = useState<NoticeRule[]>([]);
  const [data, setData] = useState<NoticeSendPage | null>(null);
  const [counts, setCounts] = useState<Record<string, number> | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [open, setOpen] = useState<number | null>(null);

  function params(withStatus: string) {
    const q = new URLSearchParams({ page: String(page) });
    if (withStatus) q.set('status', withStatus);
    if (trigger) q.set('trigger', trigger);
    if (term.trim()) q.set('search', term.trim());
    return q;
  }

  async function load() {
    try {
      setData(await api<NoticeSendPage>(`/api/billing/notices/sends?${params(status)}`));
    } catch (e) {
      setError(errorMessage(e));
    }
    // Counts for the tiles, with the same notice and search filters.
    Promise.all(
      statusTiles.map((t) => {
        const q = params(t.value);
        q.set('page', '1');
        return api<NoticeSendPage>(`/api/billing/notices/sends?${q}`).then((r) => [t.value, r.total] as const);
      }),
    )
      .then((pairs) => setCounts(Object.fromEntries(pairs)))
      .catch(() => setCounts(null));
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
  const filtered = status !== '' || trigger !== '' || search.trim() !== '';
  function clear() {
    setStatus('');
    setTrigger('');
    setSearch('');
    setPage(1);
  }

  return (
    <>
      <BmTiles
        label="Notices by how they went"
        columns={4}
        tiles={statusTiles.map((t) => ({
          id: t.value,
          label: t.label,
          note: t.note,
          tone: t.tone,
          value: counts ? counts[t.value].toLocaleString('en-AU') : '…',
          pressed: status === t.value,
          onClick: () => {
            setStatus(status === t.value ? '' : t.value);
            setPage(1);
          },
        }))}
      />
      <section className="card bm-list" aria-labelledby="notice-log-heading" aria-busy={!data}>
        <div className="bm-list-head">
          <BmHead
            id="notice-log-heading"
            title="What was sent"
            sub="Every plan and payment notice made for a practice, and whether it reached them. Click a notice to see its message."
            actions={
              canEdit && (
                <button
                  type="button"
                  className="primary"
                  disabled={busy !== null}
                  onClick={() => act('run', async () => (await api<{ message: string }>('/api/billing/notices/run', { method: 'POST' })).message)}
                >
                  {busy === 'run' ? 'Checking…' : 'Check and send now'}
                </button>
              )
            }
          />
          <BmHelp>
            <p>
              Notices go through Kavanii to the practice owners (bell and email, and a text for critical ones). A practice with no owner in Kavanii gets
              an email at its billing email instead. Failed ones are tried again for two days.
            </p>
          </BmHelp>
        </div>
        <BmFilterBar active={filtered} onClear={clear} end={data && <span className="bm-count">{data.total.toLocaleString('en-AU')} notices</span>}>
          <SearchBox id="notice-search" label="Search notices" placeholder="Practice, title or notice id" value={search} onChange={(v) => (setPage(1), setSearch(v))} />
          <BmSelect
            id="notice-trigger"
            label="Notice"
            value={trigger}
            onChange={(v) => {
              setTrigger(v);
              setPage(1);
            }}
            options={[{ value: '', label: 'All notices' }, ...rules.map((r) => ({ value: r.trigger, label: r.name }))]}
          />
          <FilterChips
            label="Status"
            value={status}
            onChange={(v) => {
              setStatus(v);
              setPage(1);
            }}
            options={[
              { value: '', label: 'All' },
              { value: 'failed', label: 'Not sent' },
              { value: 'held', label: 'Held back' },
            ]}
          />
        </BmFilterBar>
        <BmNotice error={error} message={message} />
        {!data && !error && (
          <table className="responsive core-table" aria-label="Loading notices">
            <SkeletonRows columns={5} rows={4} />
          </table>
        )}
        {data && data.items.length === 0 && (
          <EmptyState icon="send" title={filtered ? 'No notices match' : 'No notices sent yet'}>
            {filtered ? (
              <p>
                Try another search, or{' '}
                <button type="button" className="link" onClick={clear}>
                  clear the filters
                </button>
                .
              </p>
            ) : (
              <p>Notices show here once one is due for a practice. Set them up under Rules and wording.</p>
            )}
          </EmptyState>
        )}
        {data && data.items.length > 0 && (
          <div className="bm-table-wrap">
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
                  <Fragment key={s.id}>
                    <tr {...rowOpen(() => setOpen(open === s.id ? null : s.id))} className={`bm-row${open === s.id ? ' is-open' : ''}`}>
                      <td data-label="Made" className="bm-nowrap">
                        {formatDate(s.createdUtc)}
                      </td>
                      <td data-label="Practice" className="bm-name">
                        <a href={`#/billing/accounts/${s.accountId}`}>{s.practiceName}</a>
                      </td>
                      <td data-label="Notice" className="bm-wide">
                        <button type="button" className="link" aria-expanded={open === s.id} onClick={() => setOpen(open === s.id ? null : s.id)}>
                          {s.title}
                        </button>
                        <span className="bm-sub">
                          {s.triggerName} · {severityLabels[s.severity] ?? s.severity} · wording v{s.templateVersion}
                        </span>
                      </td>
                      <td data-label="How it went">
                        <span className={`badge ${statusTone(s.status)}`}>{s.statusLabel}</span>
                        <span className="bm-sub">
                          {s.route ? (s.route === 'email' ? 'Emailed directly' : 'Through Kavanii') : ''}
                          {s.nextAttemptUtc && s.status === 'retrying' ? ` · next try ${formatDate(s.nextAttemptUtc)}` : ''}
                        </span>
                        {s.lastError && <span className="bm-sub">{s.lastError}</span>}
                      </td>
                      <td data-label="Actions">
                        <div className="bm-row-actions">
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
                              {busy === `refresh-${s.id}` ? 'Checking…' : 'Check again'}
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
                    {open === s.id && (
                      <tr className="bm-detail-row">
                        <td colSpan={5}>
                          <div className="bm-grid-2">
                            <div>
                              <p className="bm-message">{s.message}</p>
                              <p className="muted small">
                                Notice id {s.noticeId}. Made by {s.createdBy}. Sent by {s.channels.map((c) => channelLabels[c] ?? c).join(', ')}.
                                {s.attempts > 0 ? ` ${s.attempts} tr${s.attempts === 1 ? 'y' : 'ies'}.` : ''}
                              </p>
                            </div>
                            <div>
                              <h3 className="bm-section-title small">Deliveries</h3>
                              {s.deliveries.length === 0 ? (
                                <p className="muted small">No delivery details yet.</p>
                              ) : (
                                <ul className="bm-deliveries">
                                  {s.deliveries.map((d, i) => (
                                    <li key={i}>
                                      <span className={`badge ${statusTone(d.status)}`}>{d.status}</span>
                                      <span>
                                        {channelLabels[d.channel] ?? d.channel}
                                        {d.address ? ` to ${d.address}` : ''}
                                      </span>
                                      {d.detail && <span className="muted">{d.detail}</span>}
                                    </li>
                                  ))}
                                </ul>
                              )}
                            </div>
                          </div>
                        </td>
                      </tr>
                    )}
                  </Fragment>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {data && pages > 1 && <Pager page={page} pages={pages} total={data.total} noun="notices" onPage={setPage} disabled={!data} />}
      </section>
    </>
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

  const on = rules?.filter((r) => r.enabled || r.manual).length ?? 0;
  return (
    <section className="card bm-list" aria-labelledby="notice-rules-heading">
      <div className="bm-list-head">
        <BmHead
          id="notice-rules-heading"
          title="Rules and wording"
          sub={rules ? `${on} of ${rules.length} notices are on. Turn each on or off, choose how it’s sent and change its words.` : 'Loading…'}
        />
        <BmHelp>
          <p>
            Text messages are only for critical notices. A change to the words makes a new version; each notice records the version it used. Only the
            Back Office sends these notices: Kavanii doesn't send its own.
          </p>
        </BmHelp>
      </div>
      <BmNotice error={error} message={message} />
      {!rules && !error && (
        <table className="responsive core-table" aria-label="Loading rules">
          <SkeletonRows columns={4} rows={6} />
        </table>
      )}
      {rules && (
        <div className="bm-rules">
          {rules.map((r) =>
            editing === r.trigger ? (
              <div key={r.trigger} className="bm-rule is-editing">
                <RuleForm
                  rule={r}
                  onCancel={() => setEditing(null)}
                  onSaved={async (text) => {
                    setEditing(null);
                    setMessage(text);
                    await load();
                  }}
                />
              </div>
            ) : (
              <article key={r.trigger} className={`bm-rule${!r.manual && !r.enabled ? ' is-off' : ''}`} aria-labelledby={`rule-${r.trigger}`}>
                <div className="bm-rule-top">
                  <h3 id={`rule-${r.trigger}`}>{r.name}</h3>
                  {r.manual ? (
                    <span className="badge neutral">Sent by staff</span>
                  ) : (
                    <span className={`badge ${r.enabled ? 'ok' : 'neutral'}`}>{r.enabled ? 'On' : 'Off'}</span>
                  )}
                </div>
                <p className="muted small">{r.when}</p>
                <p className="small">
                  <strong>{severityLabels[r.severity]}</strong> · {r.channels.map((c) => channelLabels[c] ?? c).join(', ') || 'No channels'}
                  {r.daysLabel && r.days != null && (
                    <>
                      {' '}
                      · {r.daysLabel}: {r.days}
                    </>
                  )}
                </p>
                <p className="small">“{r.template.title}”</p>
                <div className="bm-rule-foot">
                  <span className="muted small">
                    Wording v{r.templateVersion} of {r.versions} · changed by {r.updatedBy}
                  </span>
                  {canEdit && (
                    <button type="button" className="secondary small" onClick={() => setEditing(r.trigger)}>
                      Change<span className="visually-hidden"> {r.name}</span>
                    </button>
                  )}
                </div>
              </article>
            ),
          )}
        </div>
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
    <form onSubmit={submit} className="bm-rule-form" aria-label={`Change ${rule.name}`}>
      <h3 className="bm-wide">Change: {rule.name}</h3>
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
      <label className="bm-wide">
        Title <input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={120} />
      </label>
      <label className="bm-wide">
        Message <textarea value={text} onChange={(e) => setText(e.target.value)} rows={4} maxLength={1000} />
      </label>
      <label>
        Kavanii page to open <input value={link} onChange={(e) => setLink(e.target.value)} maxLength={200} />
      </label>
      <p className="muted small">You can use {placeholders.join(' ')}.</p>
      {preview && (
        <div className="bm-preview bm-wide" aria-live="polite">
          <strong>Preview: {preview.title}</strong>
          <p>{preview.message}</p>
          {preview.problem && <p className="error">{preview.problem}</p>}
        </div>
      )}
      {error && (
        <p className="error bm-wide" role="alert">
          {error}
        </p>
      )}
      <div className="row bm-wide">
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
