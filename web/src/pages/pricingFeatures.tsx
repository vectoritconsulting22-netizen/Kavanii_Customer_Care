import { useEffect, useState, type FormEvent } from 'react';
import { api, canEditPricing, errorMessage, type Me } from '../api';
import type { FeatureKind, FeatureMatrix, MatrixPlan, PlanFeature } from './pricingApi';
import { Skeleton, useInlineConfirm } from './coreUi';

/** Which plan includes which feature. Every existing feature stays in every plan (D7); customers never lose one. */
export function FeaturesTab({ me }: { me: Me }) {
  const [data, setData] = useState<FeatureMatrix | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [removing, setRemoving] = useState<{ plan: MatrixPlan; feature: PlanFeature } | null>(null);
  const [busy, setBusy] = useState(false);
  const canEdit = canEditPricing(me);

  async function load() {
    setError(null);
    try {
      setData(await api<FeatureMatrix>('/api/pricing/features'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function add(plan: MatrixPlan, feature: PlanFeature) {
    setBusy(true);
    setError(null);
    try {
      await api(`/api/pricing/plans/${plan.code}/features/${feature.key}`, { method: 'PUT' });
      setMessage(`${plan.name} now includes ${feature.name}.`);
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const kept = (planCode: string, key: string) =>
    data?.grandfathered.find((g) => g.planCode === planCode && g.featureKey === key)?.customers ?? 0;

  return (
    <>
      <div role="status">{message && <p className="notice ok">{message}</p>}</div>
      {removing && (
        <RemoveFeature
          plan={removing.plan}
          feature={removing.feature}
          onClose={() => setRemoving(null)}
          onDone={async (text) => {
            setRemoving(null);
            setMessage(text);
            await load();
          }}
        />
      )}
      <section className="card" aria-labelledby="features-heading">
        <h2 id="features-heading">What each plan includes</h2>
        <p className="muted small">
          Every plan has all of Kavanii. Plans differ by practitioners and locations; AI is paid with credits. A paid
          add-on is for a future module sold on its own. Customers never lose a feature they already have.
        </p>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!data && !error && <Skeleton lines={6} label="Loading features…" />}
        {data && (
          <table className="responsive core-table pricing-table">
            <thead>
              <tr>
                <th scope="col">Feature</th>
                {data.plans.map((p) => (
                  <th scope="col" key={p.code}>
                    {p.name}
                    <br />
                    <span className="muted small">
                      {p.customers} customer{p.customers === 1 ? '' : 's'}
                    </span>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {data.features.map((f) => (
                <tr key={f.key}>
                  <th scope="row" data-label="Feature">
                    {f.name}
                    <br />
                    <span className="muted small">
                      {f.group} · {f.kindLabel}
                      {!f.active && ' · Hidden'}
                    </span>
                  </th>
                  {data.plans.map((p) => {
                    const included = p.featureKeys.includes(f.key);
                    const keeping = kept(p.code, f.key);
                    return (
                      <td key={p.code} data-label={p.name}>
                        {included ? <span className="badge ok">Included</span> : <span className="badge neutral">Not included</span>}
                        {keeping > 0 && (
                          <>
                            <br />
                            <span className="muted small">
                              {keeping} customer{keeping === 1 ? '' : 's'} keep it
                            </span>
                          </>
                        )}
                        {canEdit && (
                          <>
                            <br />
                            {included ? (
                              <button
                                type="button"
                                className="link"
                                disabled={busy}
                                onClick={() => setRemoving({ plan: p, feature: f })}
                              >
                                Remove<span className="visually-hidden"> {f.name} from {p.name}</span>
                              </button>
                            ) : (
                              f.active && (
                                <button type="button" className="link" disabled={busy} onClick={() => add(p, f)}>
                                  Add<span className="visually-hidden"> {f.name} to {p.name}</span>
                                </button>
                              )
                            )}
                          </>
                        )}
                      </td>
                    );
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
      {data && canEdit && <AddFeature onSaved={async (text) => { setMessage(text); await load(); }} />}
    </>
  );
}

function RemoveFeature({
  plan,
  feature,
  onClose,
  onDone,
}: {
  plan: MatrixPlan;
  feature: PlanFeature;
  onClose: () => void;
  onDone: (message: string) => void | Promise<void>;
}) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const hasCustomers = plan.customers > 0;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (hasCustomers && !reason.trim()) {
      setError('Say why the feature is leaving the plan.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const result = await api<{ customersKeepingIt: number }>(
        `/api/pricing/plans/${plan.code}/features/${feature.key}/remove`,
        { method: 'POST', body: { grandfather: hasCustomers, reason: reason.trim() || null } },
      );
      await onDone(
        `${plan.name} no longer includes ${feature.name} for new customers.` +
          (result.customersKeepingIt > 0 ? ` ${result.customersKeepingIt} existing customers keep it.` : ''),
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card highlight" aria-labelledby="remove-feature-heading">
      <h2 id="remove-feature-heading">
        Remove {feature.name} from {plan.name}?
      </h2>
      <form onSubmit={submit} className="grid-form">
        {hasCustomers ? (
          <>
            <p className="pricing-wide">
              {plan.customers} customer{plan.customers === 1 ? ' is' : 's are'} on this plan. They keep {feature.name};
              only new customers won't get it.
            </p>
            <div className="field pricing-wide">
              <label htmlFor="remove-reason">Why is it leaving the plan?</label>
              <input id="remove-reason" maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} />
            </div>
          </>
        ) : (
          <p className="pricing-wide">Nobody is on this plan, so no customer is affected.</p>
        )}
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Removing…' : 'Remove from plan'}
          </button>
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
        </div>
      </form>
    </section>
  );
}

function AddFeature({ onSaved }: { onSaved: (message: string) => void | Promise<void> }) {
  const [key, setKey] = useState('');
  const [name, setName] = useState('');
  const [group, setGroup] = useState('');
  const [kind, setKind] = useState<FeatureKind>('add_on');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  async function submit(event: FormEvent) {
    event.preventDefault();
    const ok = await ask(
      kind === 'core'
        ? `Add ${name} to every plan?`
        : `Add ${name} as a paid add-on? It won't be in any plan until you add it to one.`,
      { confirmLabel: 'Add feature' },
    );
    if (!ok) return;
    setBusy(true);
    setError(null);
    try {
      await api('/api/pricing/features', { method: 'POST', body: { key, name, group, kind } });
      await onSaved(`Added ${name}.`);
      setKey('');
      setName('');
      setGroup('');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="add-feature-heading">
      <h2 id="add-feature-heading">Add a feature</h2>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="feature-name">Name practices see</label>
          <input id="feature-name" required maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="feature-key">Short key</label>
          <input
            id="feature-key"
            required
            maxLength={50}
            pattern="[a-z0-9][a-z0-9-]{1,49}"
            value={key}
            onChange={(e) => setKey(e.target.value.toLowerCase())}
            aria-describedby="feature-key-help"
          />
          <p id="feature-key-help" className="muted small">
            Lower-case letters, numbers and dashes, for example aged-care. Can't be changed later.
          </p>
        </div>
        <div className="field">
          <label htmlFor="feature-group">Group</label>
          <input id="feature-group" required maxLength={50} value={group} onChange={(e) => setGroup(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="feature-kind">Kind</label>
          <select id="feature-kind" value={kind} onChange={(e) => setKind(e.target.value as FeatureKind)}>
            <option value="core">Included in every plan</option>
            <option value="add_on">Paid add-on (later)</option>
          </select>
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Adding…' : 'Add feature'}
          </button>
        </div>
        {confirmUi && <div className="pricing-wide">{confirmUi}</div>}
      </form>
    </section>
  );
}
