// Results: per campaign (leads, MQL or better, content, email and SMS, ad spend, cost per lead), leads by source, spend
// by platform, and ad spend imports from Google Ads, LinkedIn and Meta exports.
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDay, formatMoney } from '../api';
import {
  addAdSpend,
  adPlatformLabels,
  adPlatforms,
  deleteAdSpend,
  formatDollars,
  getAdSpend,
  getResults,
  importAdSpend,
  isGuid,
  linkAdCampaign,
  type AdImportResult,
} from './marketingEngageApi';
import { Bars, ConfirmButton, EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import { RevenueSection } from './marketingRevenue';
import './marketingEngage.css';

const periods = [
  { days: 30, label: 'Last 30 days' },
  { days: 90, label: 'Last 90 days' },
  { days: 365, label: 'Last 12 months' },
];

function isoDay(d: Date) {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

function rate(n: number | null) {
  return n == null ? '—' : `${n.toFixed(1)}%`;
}

export function ResultsTab({ manage }: { manage: boolean }) {
  const [days, setDays] = useState(90);
  const from = isoDay(new Date(Date.now() - (days - 1) * 86400000));
  const to = isoDay(new Date());
  const results = useLoad(() => getResults(from, to), [from, to]);
  const spend = useLoad(() => getAdSpend(from, to), [from, to]);
  const reload = () => {
    results.reload();
    spend.reload();
  };
  const r = results.data;

  return (
    <section aria-labelledby="res-title" className="eng-stack">
      <div className="gx-section-head">
        <div>
          <h2 id="res-title">Results</h2>
          <p>What each campaign brought in and what it cost. Ad spend comes from the exports you import below.</p>
        </div>
        <div className="gx-field">
          <label htmlFor="res-period">Period</label>
          <select id="res-period" value={days} onChange={(e) => setDays(Number(e.target.value))}>
            {periods.map((p) => (
              <option key={p.days} value={p.days}>
                {p.label}
              </option>
            ))}
          </select>
        </div>
      </div>
      <ErrorText error={results.error} />
      {!r && !results.error && <Skeleton rows={4} variant="cards" label="Loading results…" />}
      {r && (
        <>
          <ul className="eng-stats" aria-label="Totals">
            <li className="eng-stat">
              <strong>{r.totals.leads}</strong>
              <span>New leads</span>
            </li>
            <li className="eng-stat">
              <strong>{r.totals.qualified}</strong>
              <span>MQL or better</span>
            </li>
            <li className="eng-stat">
              <strong>{formatDollars(r.totals.adSpend)}</strong>
              <span>Ad spend</span>
            </li>
            <li className="eng-stat">
              <strong>{formatDollars(r.totals.costPerLead)}</strong>
              <span>Cost per lead</span>
            </li>
            <li className="eng-stat">
              <strong>{formatDollars(r.totals.costPerQualified)}</strong>
              <span>Cost per MQL</span>
            </li>
          </ul>
          <p className="muted small">
            {r.qualifiedMeans} {r.opensNote}
          </p>
          <RevenueSection from={from} to={to} />
          <h3 className="eng-h3">By campaign</h3>
          {r.campaigns.length === 0 ? (
            <EmptyState
              icon="chart"
              title="No results in this period"
              text={
                'Results appear once leads, sends or ad spend are linked to a campaign. ' +
                'Start by importing an ad export below.'
              }
            />
          ) : (
            <div className="eng-scroll">
              <table className="responsive card eng-results">
                <thead>
                  <tr>
                    <th scope="col">Campaign</th>
                    <th scope="col">Leads</th>
                    <th scope="col">MQL+</th>
                    <th scope="col">Content</th>
                    <th scope="col">Emails</th>
                    <th scope="col">Opened</th>
                    <th scope="col">Clicked</th>
                    <th scope="col">SMS</th>
                    <th scope="col">Ad spend</th>
                    <th scope="col">Per lead</th>
                    <th scope="col">Per MQL</th>
                  </tr>
                </thead>
                <tbody>
                  {r.campaigns.map((c) => (
                    <tr key={c.campaignId ?? 'none'}>
                      <th scope="row" data-label="Campaign">
                        {c.campaignId ? c.name : <span className="muted">{c.name}</span>}
                      </th>
                      <td data-label="Leads">{c.leads}</td>
                      <td data-label="MQL+">{c.qualified}</td>
                      <td data-label="Content">{c.contentItems}</td>
                      <td data-label="Emails">{c.emailsSent}</td>
                      <td data-label="Opened">{rate(c.openRate)}</td>
                      <td data-label="Clicked">{rate(c.clickRate)}</td>
                      <td data-label="SMS">
                        {c.smsSent}
                        {c.smsParts > c.smsSent && <span className="muted small"> ({c.smsParts} parts)</span>}
                      </td>
                      <td data-label="Ad spend">{formatDollars(c.adSpend)}</td>
                      <td data-label="Per lead">{formatDollars(c.costPerLead)}</td>
                      <td data-label="Per MQL">{formatDollars(c.costPerQualified)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <div className="eng-grid">
            <div className="card eng-card">
              <h3 className="eng-h3">Leads by source</h3>
              {r.leadsBySource.length === 0 ? (
                <p className="muted">No new leads in this period.</p>
              ) : (
                <Bars
                  label="Leads by source"
                  rows={r.leadsBySource.map((x) => ({ key: x.source, value: x.leads, note: `${x.qualified} MQL+` }))}
                />
              )}
            </div>
            {r.referrals && (
              <div className="card eng-card">
                <h3 className="eng-h3">Referral program</h3>
                {r.referrals.referred === 0 ? (
                  <p className="muted">No practices joined with a referral code in this period.</p>
                ) : (
                  <dl className="facts">
                    <dt>Practices referred</dt>
                    <dd>{r.referrals.referred}</dd>
                    <dt>Went on to pay</dt>
                    <dd>{r.referrals.paying}</dd>
                    <dt>Referrer rewarded</dt>
                    <dd>{r.referrals.rewarded}</dd>
                    <dt>Rewards (ex GST)</dt>
                    <dd>
                      {formatMoney(r.referrals.rewardCostCents)}
                      {r.referrals.costPerPayingCents != null && (
                        <span className="muted small"> · {formatMoney(r.referrals.costPerPayingCents)} per paying practice</span>
                      )}
                    </dd>
                  </dl>
                )}
                <p className="small">
                  <a href="#/referrals">Open Referrals</a>
                </p>
              </div>
            )}
            <div className="card eng-card">
              <h3 className="eng-h3">Spend by platform</h3>
              {r.spendByPlatform.length === 0 ? (
                <p className="muted">No ad spend in this period. Import an export below.</p>
              ) : (
                <Bars
                  label="Spend by platform"
                  format={(n) => formatDollars(n)}
                  rows={r.spendByPlatform.map((x) => ({
                    key: adPlatformLabels[x.platform] ?? x.platform,
                    value: x.spend,
                  }))}
                />
              )}
            </div>
          </div>
          {r.unmatchedAdCampaigns.length > 0 && (
            <Unmatched items={r.unmatchedAdCampaigns} manage={manage} onLinked={reload} />
          )}
        </>
      )}
      <h3 className="eng-h3">Ad spend</h3>
      {manage && <ImportSpend onDone={reload} />}
      {manage && <ManualSpend onDone={reload} />}
      <ErrorText error={spend.error} />
      {spend.data && spend.data.campaigns.length === 0 && (
        <p className="muted">No ad spend recorded for this period yet.</p>
      )}
      {spend.data && spend.data.campaigns.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Ad campaign</th>
              <th scope="col">Platform</th>
              <th scope="col">Days</th>
              <th scope="col">Clicks</th>
              <th scope="col">Spend</th>
              <th scope="col">Our campaign</th>
            </tr>
          </thead>
          <tbody>
            {spend.data.campaigns.map((c) => (
              <tr key={c.platform + c.adCampaign}>
                <td data-label="Ad campaign" className="break">
                  {c.adCampaign}
                  <div className="muted small">
                    {formatDay(c.first)} to {formatDay(c.last)}
                  </div>
                </td>
                <td data-label="Platform">{adPlatformLabels[c.platform] ?? c.platform}</td>
                <td data-label="Days">{c.days}</td>
                <td data-label="Clicks">{c.clicks}</td>
                <td data-label="Spend">{formatDollars(c.spend)}</td>
                <td data-label="Our campaign">
                  {c.campaignName ?? (c.campaignId ? 'Linked' : <span className="muted">Not linked</span>)}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {manage && spend.data && spend.data.manual.length > 0 && (
        <details>
          <summary>Spend added by hand</summary>
          <ul className="eng-list small">
            {spend.data.manual.map((m) => (
              <li key={m.id}>
                {formatDay(m.date)} · {adPlatformLabels[m.platform] ?? m.platform} · {m.adCampaign} ·{' '}
                {formatDollars(m.spend)} ({m.createdBy}){' '}
                <ConfirmButton
                  label="Remove"
                  question="Remove this spend?"
                  confirmLabel="Yes, remove"
                  tone="bad"
                  onConfirm={() => void deleteAdSpend(m.id).then(reload)}
                />
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  );
}

function Unmatched({
  items,
  manage,
  onLinked,
}: {
  items: { platform: string; adCampaign: string; spend: number }[];
  manage: boolean;
  onLinked: () => void;
}) {
  const [ids, setIds] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  return (
    <div className="card eng-card">
      <h3 className="eng-h3">Ad campaigns not linked to a campaign</h3>
      <p className="muted small">
        Link each to one of our campaigns so its spend counts towards cost per lead. The link stays for future imports.
      </p>
      <ErrorText error={error} />
      <ul className="eng-list">
        {items.map((x) => {
          const key = x.platform + '|' + x.adCampaign;
          const value = ids[key] ?? '';
          return (
            <li key={key} className="eng-link-row">
              <span className="break">
                {x.adCampaign}{' '}
                <span className="muted small">
                  ({adPlatformLabels[x.platform] ?? x.platform}, {formatDollars(x.spend)})
                </span>
              </span>
              {manage && (
                <form
                  className="row"
                  onSubmit={async (e) => {
                    e.preventDefault();
                    setError(null);
                    try {
                      await linkAdCampaign(x.platform, x.adCampaign, value.trim());
                      onLinked();
                    } catch (err) {
                      setError(errorMessage(err));
                    }
                  }}
                >
                  <label htmlFor={`link-${key}`} className="visually-hidden">
                    Campaign id for {x.adCampaign}
                  </label>
                  <input
                    id={`link-${key}`}
                    placeholder="Campaign id"
                    value={value}
                    onChange={(e) => setIds({ ...ids, [key]: e.target.value })}
                  />
                  <button type="submit" className="secondary" disabled={!isGuid(value)}>
                    Link
                  </button>
                </form>
              )}
            </li>
          );
        })}
      </ul>
    </div>
  );
}

const exportHelp: Record<string, string> = {
  'google-ads': 'Google Ads: Campaigns, add Segment > Time > Day, then Download > CSV.',
  linkedin: 'Campaign Manager: Export, campaign performance, time breakdown Daily, CSV.',
  meta: 'Ads Manager: Breakdown > By time > Day, then Export table data > CSV.',
};

function ImportSpend({ onDone }: { onDone: () => void }) {
  const [platform, setPlatform] = useState('google-ads');
  const [csv, setCsv] = useState('');
  const [check, setCheck] = useState<AdImportResult | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function run(dryRun: boolean) {
    setBusy(true);
    setError(null);
    setDone(null);
    try {
      const r = await importAdSpend(platform, csv, dryRun);
      if (dryRun) setCheck(r);
      else {
        setCheck(null);
        setDone(
          `Imported ${r.rows} days of spend (${formatDollars(r.spend)}) ` +
            `from ${formatDay(r.from)} to ${formatDay(r.to)}` +
            (r.replacedRows ? `, replacing ${r.replacedRows} earlier rows for those days.` : '.'),
        );
        onDone();
      }
    } catch (e) {
      setError(errorMessage(e));
      setCheck(null);
    } finally {
      setBusy(false);
    }
  }

  return (
    <form
      className="card grid-form"
      aria-label="Import ad spend"
      onSubmit={(e) => {
        e.preventDefault();
        void run(false);
      }}
    >
      <div className="field">
        <label htmlFor="imp-platform">Export from</label>
        <select
          id="imp-platform"
          value={platform}
          onChange={(e) => {
            setPlatform(e.target.value);
            setCheck(null);
          }}
        >
          {adPlatforms
            .filter((p) => p !== 'other')
            .map((p) => (
              <option key={p} value={p}>
                {adPlatformLabels[p]}
              </option>
            ))}
        </select>
        <span className="muted small">
          {exportHelp[platform]} In A$, by day. Importing again replaces the same days.
        </span>
      </div>
      <div className="field">
        <label htmlFor="imp-file">CSV file</label>
        <input
          id="imp-file"
          type="file"
          accept=".csv,text/csv,.tsv,text/tab-separated-values"
          onChange={async (e) => {
            const file = e.target.files?.[0];
            setCheck(null);
            setDone(null);
            setCsv(file ? await file.text() : '');
          }}
        />
      </div>
      {check && (
        <div className="notice" role="status">
          {check.rows} days across {check.campaigns} ad campaigns, {formatDollars(check.spend)},{' '}
          {formatDay(check.from)} to {formatDay(check.to)}.
          {check.replacedRows > 0 && ` Replaces ${check.replacedRows} rows already imported for those days.`}
          {check.problems.length > 0 && (
            <ul className="error small">
              {check.problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          )}
        </div>
      )}
      {done && (
        <p className="notice ok" role="status">
          {done}
        </p>
      )}
      <ErrorText error={error} />
      <div className="row">
        <button type="button" className="secondary" disabled={busy || !csv} onClick={() => void run(true)}>
          Check the file
        </button>
        <button type="submit" className="primary" disabled={busy || !csv || (check?.problems.length ?? 0) > 0}>
          {busy ? 'Importing…' : 'Import'}
        </button>
      </div>
    </form>
  );
}

function ManualSpend({ onDone }: { onDone: () => void }) {
  const [open, setOpen] = useState(false);
  const [form, setForm] = useState({
    platform: 'other',
    date: isoDay(new Date()),
    adCampaign: '',
    spend: '',
    campaignId: '',
  });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await addAdSpend({
        platform: form.platform,
        date: form.date,
        adCampaign: form.adCampaign,
        spend: Number(form.spend.replace(/[$,\s]/g, '')),
        campaignId: form.campaignId.trim() || undefined,
      });
      setForm({ ...form, adCampaign: '', spend: '' });
      setOpen(false);
      onDone();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  if (!open)
    return (
      <p>
        <button type="button" className="secondary" onClick={() => setOpen(true)}>
          Add spend by hand
        </button>
      </p>
    );
  return (
    <form className="card grid-form" onSubmit={submit} aria-label="Add spend by hand">
      <div className="field">
        <label htmlFor="ms-platform">Platform</label>
        <select id="ms-platform" value={form.platform} onChange={(e) => setForm({ ...form, platform: e.target.value })}>
          {adPlatforms.map((p) => (
            <option key={p} value={p}>
              {adPlatformLabels[p]}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="ms-date">Day</label>
        <input
          id="ms-date"
          type="date"
          required
          value={form.date}
          onChange={(e) => setForm({ ...form, date: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor="ms-name">Ad campaign name</label>
        <input
          id="ms-name"
          required
          maxLength={300}
          value={form.adCampaign}
          onChange={(e) => setForm({ ...form, adCampaign: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor="ms-spend">Spend (A$)</label>
        <input
          id="ms-spend"
          required
          inputMode="decimal"
          value={form.spend}
          onChange={(e) => setForm({ ...form, spend: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor="ms-campaign">Our campaign id (optional)</label>
        <input
          id="ms-campaign"
          value={form.campaignId}
          onChange={(e) => setForm({ ...form, campaignId: e.target.value })}
        />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          Add spend
        </button>
        <button type="button" className="secondary" onClick={() => setOpen(false)}>
          Cancel
        </button>
      </div>
    </form>
  );
}
