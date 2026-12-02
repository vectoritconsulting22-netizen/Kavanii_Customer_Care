import { useEffect, useState, type FormEvent } from 'react';
import { api, canEditPricing, errorMessage, formatDay, formatMoney, parseDollars, type Me } from '../api';
import type { PriceVersion, PricingPolicies } from './pricingApi';
import { Skeleton } from './coreUi';

export function VersionsTab() {
  const [versions, setVersions] = useState<PriceVersion[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<PriceVersion[]>('/api/pricing/versions')
      .then(setVersions)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  const byPlan = new Map<string, PriceVersion[]>();
  for (const v of versions ?? []) byPlan.set(v.planCode, [...(byPlan.get(v.planCode) ?? []), v]);

  return (
    <section className="card" aria-labelledby="versions-heading">
      <h2 id="versions-heading">Price versions</h2>
      <p className="muted small">
        Each price change is a new version. Stripe keeps customers on the price they signed up at, so older versions
        stay in use until a customer's plan is changed. Prices exclude GST.
      </p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!versions && !error && <Skeleton lines={4} label="Loading versions…" />}
      {[...byPlan.entries()].map(([plan, rows]) => (
        <div key={plan} className="pricing-version-group">
          <h3>{plan}</h3>
          <table className="responsive core-table pricing-table">
            <thead>
              <tr>
                <th scope="col">Version</th>
                <th scope="col" className="num">
                  Month
                </th>
                <th scope="col" className="num">
                  Year
                </th>
                <th scope="col">Practitioners</th>
                <th scope="col">Extra each</th>
                <th scope="col">Locations</th>
                <th scope="col">Made</th>
                <th scope="col">Status</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((v) => (
                <tr key={v.id}>
                  <td data-label="Version">v{v.version}</td>
                  <td data-label="Month" className="num">
                    {formatMoney(v.monthlyExGstCents)}
                  </td>
                  <td data-label="Year" className="num">
                    {formatMoney(v.annualExGstCents)}
                  </td>
                  <td data-label="Practitioners">{v.includedPractitioners}</td>
                  <td data-label="Extra each">
                    {v.extraPractitionerCents > 0 ? formatMoney(v.extraPractitionerCents) : 'None'}
                  </td>
                  <td data-label="Locations">
                    {v.includedLocations}
                    {v.extraLocationCents > 0 && (
                      <span className="muted small"> + {formatMoney(v.extraLocationCents)} each</span>
                    )}
                  </td>
                  <td data-label="Made">
                    {formatDay(v.createdUtc)}
                    <br />
                    <span className="muted small">{v.createdBy}</span>
                  </td>
                  <td data-label="Status">
                    {v.isCurrent ? <span className="badge ok">Current</span> : <span className="badge neutral">Older</span>}{' '}
                    {v.inStripe ? (
                      <span className="badge ok">In Stripe</span>
                    ) : (
                      v.isCurrent && <span className="badge warn">Needs syncing</span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ))}
    </section>
  );
}

export function PoliciesTab({ me }: { me: Me }) {
  const canEdit = canEditPricing(me);
  const [loaded, setLoaded] = useState<PricingPolicies | null>(null);
  const [trialDays, setTrialDays] = useState('');
  const [graceDays, setGraceDays] = useState('');
  const [cancelAtPeriodEnd, setCancelAtPeriodEnd] = useState(true);
  const [includedLocations, setIncludedLocations] = useState('');
  const [extraLocation, setExtraLocation] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  function show(p: PricingPolicies) {
    setLoaded(p);
    setTrialDays(String(p.trialDays));
    setGraceDays(String(p.graceDays));
    setCancelAtPeriodEnd(p.cancelAtPeriodEnd);
    setIncludedLocations(String(p.includedLocations));
    setExtraLocation((p.extraLocationCents / 100).toFixed(2));
  }

  useEffect(() => {
    api<PricingPolicies>('/api/pricing/policies')
      .then(show)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const whole = (t: string) => (/^\d+$/.test(t.trim()) ? parseInt(t.trim(), 10) : null);
    const trial = whole(trialDays);
    const grace = whole(graceDays);
    const locations = whole(includedLocations);
    const extra = parseDollars(extraLocation);
    if (trial == null || grace == null || locations == null) {
      setError('Enter whole numbers for days and locations.');
      return;
    }
    if (extra == null) {
      setError('Enter the extra location price in dollars, for example 25 or 25.00.');
      return;
    }
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      show(
        await api<PricingPolicies>('/api/pricing/policies', {
          method: 'PUT',
          body: {
            trialDays: trial,
            graceDays: grace,
            cancelAtPeriodEnd,
            includedLocations: locations,
            extraLocationCents: extra,
          },
        }),
      );
      setMessage('Policies saved.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="policies-heading">
      <h2 id="policies-heading">Policies</h2>
      {!canEdit && <p className="muted small">Only Platform Owners can change these.</p>}
      {!loaded && !error && <Skeleton lines={4} label="Loading policies…" />}
      {loaded && (
        <form onSubmit={submit} className="grid-form">
          <fieldset disabled={!canEdit || busy} className="pricing-fieldset">
            <legend className="visually-hidden">Subscription policies</legend>
            <div className="field">
              <label htmlFor="policy-trial">Trial length, days</label>
              <input
                id="policy-trial"
                inputMode="numeric"
                required
                value={trialDays}
                onChange={(e) => setTrialDays(e.target.value)}
                aria-describedby="policy-trial-help"
              />
              <p id="policy-trial-help" className="muted small">
                For new trials. Trials already running keep their end date.
              </p>
            </div>
            <div className="field">
              <label htmlFor="policy-grace">Payment grace, days</label>
              <input
                id="policy-grace"
                inputMode="numeric"
                required
                value={graceDays}
                onChange={(e) => setGraceDays(e.target.value)}
                aria-describedby="policy-grace-help"
              />
              <p id="policy-grace-help" className="muted small">
                How long a practice keeps access after a failed payment.
              </p>
            </div>
            <div className="field">
              <label htmlFor="policy-locations">Locations included in every plan</label>
              <input
                id="policy-locations"
                inputMode="numeric"
                required
                value={includedLocations}
                onChange={(e) => setIncludedLocations(e.target.value)}
              />
            </div>
            <div className="field">
              <label htmlFor="policy-extra-location">Extra location, $ a month ex GST</label>
              <input
                id="policy-extra-location"
                inputMode="decimal"
                required
                value={extraLocation}
                onChange={(e) => setExtraLocation(e.target.value)}
              />
            </div>
            <div className="field checkbox">
              <input
                id="policy-cancel"
                type="checkbox"
                checked={cancelAtPeriodEnd}
                onChange={(e) => setCancelAtPeriodEnd(e.target.checked)}
              />
              <label htmlFor="policy-cancel">Cancelling takes effect at the end of the paid period (no refunds)</label>
            </div>
          </fieldset>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          <div role="status">{message && <p className="notice ok">{message}</p>}</div>
          {canEdit && (
            <div className="row">
              <button type="submit" className="primary" disabled={busy}>
                {busy ? 'Saving…' : 'Save policies'}
              </button>
            </div>
          )}
        </form>
      )}
      {error && !loaded && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
