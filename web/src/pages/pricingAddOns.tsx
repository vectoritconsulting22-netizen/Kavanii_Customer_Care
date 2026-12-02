import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, canEditPricing, errorMessage, formatMoney, gstOf, parseDollars, type Me } from '../api';
import { EmptyState, Skeleton, useInlineConfirm } from './coreUi';
import { addOnKindLabels, type AddOn, type AddOnKind, type AddOnList, type AddOnSyncLine } from './pricingApi';

const kinds = Object.keys(addOnKindLabels) as AddOnKind[];

export function AddOnsTab({ me }: { me: Me }) {
  const [data, setData] = useState<AddOnList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<AddOn | 'new' | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [syncing, setSyncing] = useState(false);
  const [syncLines, setSyncLines] = useState<AddOnSyncLine[] | null>(null);
  const canEdit = canEditPricing(me);
  const [ask, confirmUi] = useInlineConfirm();

  async function load() {
    setError(null);
    try {
      setData(await api<AddOnList>('/api/pricing/addons'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function sync() {
    if (
      !(await ask(
        'Sync add-ons to Stripe?\n\nA changed price becomes a new Stripe price and the old one is archived. Inactive add-ons have their Stripe price archived.',
        { confirmLabel: 'Sync to Stripe' },
      ))
    )
      return;
    setSyncing(true);
    setError(null);
    setSyncLines(null);
    try {
      setSyncLines(await api<AddOnSyncLine[]>('/api/pricing/addons/sync', { method: 'POST' }));
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setSyncing(false);
    }
  }

  const needsSync = data?.addOns.some((a) => a.needsSync) ?? false;

  return (
    <>
      <div role="status">
        {message && <p className="notice ok">{message}</p>}
        {syncLines && (
          <div className="notice ok">
            <p>{syncLines.length === 0 ? 'Nothing needed syncing.' : 'Synced to Stripe.'}</p>
            {syncLines.length > 0 && (
              <ul>
                {syncLines.map((l) => (
                  <li key={l.code}>
                    {l.code}: {l.result}
                  </li>
                ))}
              </ul>
            )}
          </div>
        )}
      </div>

      {editing && (
        <AddOnForm
          addOn={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={async (saved) => {
            setEditing(null);
            setMessage(`Saved ${saved.name}.${saved.needsSync ? ' Sync add-ons to Stripe to sell it.' : ''}`);
            await load();
          }}
        />
      )}

      <section className="card" aria-labelledby="addons-heading">
        <div className="pricing-heading-row">
          <h2 id="addons-heading">Add-ons & credit packs</h2>
          {canEdit && !editing && (
            <button type="button" className="primary" onClick={() => setEditing('new')}>
              New add-on
            </button>
          )}
        </div>
        <p className="muted small">Prices exclude GST. Add-ons are never deleted; make one inactive to stop selling it.</p>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!data && !error && <Skeleton lines={4} label="Loading add-ons…" />}
        {data && data.addOns.length === 0 && (
          <EmptyState icon="billing" title="No add-ons yet">
            <p>{canEdit ? 'Use New add-on to sell AI or SMS credit packs.' : 'A Platform Owner can add credit packs and extras.'}</p>
          </EmptyState>
        )}
        {data && data.addOns.length > 0 && (
          <table className="responsive core-table pricing-table">
            <thead>
              <tr>
                <th scope="col">Add-on</th>
                <th scope="col">Kind</th>
                <th scope="col" className="num">
                  Credits
                </th>
                <th scope="col" className="num">
                  Price
                </th>
                <th scope="col">Status</th>
                {canEdit && (
                  <th scope="col">
                    <span className="visually-hidden">Actions</span>
                  </th>
                )}
              </tr>
            </thead>
            <tbody>
              {data.addOns.map((a) => (
                <tr key={a.id}>
                  <td data-label="Add-on">
                    <strong>{a.name}</strong>
                    <br />
                    <span className="muted small">{a.code}</span>
                  </td>
                  <td data-label="Kind">{addOnKindLabels[a.kind] ?? a.kind}</td>
                  <td data-label="Credits" className="num">
                    {a.quantity ?? <span className="muted">None</span>}
                  </td>
                  <td data-label="Price" className="num">
                    {formatMoney(a.priceExGstCents)} <span className="muted small">ex GST</span>
                    <br />
                    <span className="muted small">{a.recurring ? 'Each month' : 'One-off'}</span>
                  </td>
                  <td data-label="Status">
                    {a.active ? <span className="badge ok">Active</span> : <span className="badge neutral">Inactive</span>}{' '}
                    {a.needsSync ? (
                      <span className="badge warn">Needs syncing</span>
                    ) : a.inStripe ? (
                      <span className="badge ok">In Stripe</span>
                    ) : null}
                  </td>
                  {canEdit && (
                    <td data-label="Actions" className="actions">
                      <button type="button" className="secondary" onClick={() => setEditing(a)}>
                        Edit<span className="visually-hidden"> {a.name}</span>
                      </button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>

      {data && canEdit && (
        <section className="card" aria-labelledby="addons-sync-heading">
          <h2 id="addons-sync-heading">Stripe</h2>
          <p>
            {!data.stripeConnected
              ? "Billing isn't connected to Stripe on this server."
              : needsSync
                ? 'Some add-ons have changes Stripe doesn’t have yet.'
                : 'Stripe has the current add-ons.'}
          </p>
          <button type="button" className="primary" onClick={sync} disabled={syncing || !data.stripeConnected}>
            {syncing ? 'Syncing…' : 'Sync add-ons to Stripe'}
          </button>
          {confirmUi}
        </section>
      )}
    </>
  );
}

function AddOnForm({
  addOn,
  onClose,
  onSaved,
}: {
  addOn: AddOn | null;
  onClose: () => void;
  onSaved: (saved: AddOn) => void | Promise<void>;
}) {
  const [code, setCode] = useState(addOn?.code ?? '');
  const [name, setName] = useState(addOn?.name ?? '');
  const [kind, setKind] = useState<AddOnKind>(addOn?.kind ?? 'ai-credits');
  const [quantity, setQuantity] = useState(addOn?.quantity != null ? String(addOn.quantity) : '');
  const [price, setPrice] = useState(addOn ? (addOn.priceExGstCents / 100).toFixed(2) : '');
  const [recurring, setRecurring] = useState(addOn?.recurring ?? false);
  const [active, setActive] = useState(addOn?.active ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), [addOn?.id]);

  const cents = parseDollars(price);
  const credits = kind === 'ai-credits' || kind === 'sms-credits';

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (cents == null) {
      setError('Enter the price in dollars, for example 20 or 20.00.');
      return;
    }
    const qty = quantity.trim() === '' ? null : /^\d+$/.test(quantity.trim()) ? parseInt(quantity.trim(), 10) : NaN;
    if (Number.isNaN(qty)) {
      setError('Enter the number of credits as a whole number.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const body = { code, name, kind, quantity: qty, priceExGstCents: cents, recurring, active };
      const saved = addOn
        ? await api<AddOn>(`/api/pricing/addons/${addOn.id}`, { method: 'PUT', body })
        : await api<AddOn>('/api/pricing/addons', { method: 'POST', body });
      await onSaved(saved);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card highlight" aria-labelledby="addon-form-heading">
      <h2 id="addon-form-heading" ref={heading} tabIndex={-1}>
        {addOn ? `Edit ${addOn.name}` : 'New add-on'}
      </h2>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="addon-code">Code</label>
          <input
            id="addon-code"
            required
            maxLength={30}
            value={code}
            disabled={addOn != null}
            onChange={(e) => setCode(e.target.value.toUpperCase())}
            aria-describedby="addon-code-help"
          />
          <p id="addon-code-help" className="muted small">
            For example AI-500. Can't be changed later.
          </p>
        </div>
        <div className="field">
          <label htmlFor="addon-name">Name</label>
          <input id="addon-name" required maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="addon-kind">Kind</label>
          <select id="addon-kind" value={kind} onChange={(e) => setKind(e.target.value as AddOnKind)}>
            {kinds.map((k) => (
              <option key={k} value={k}>
                {addOnKindLabels[k]}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="addon-quantity">Credits in the pack{credits ? '' : ' (optional)'}</label>
          <input
            id="addon-quantity"
            inputMode="numeric"
            required={credits}
            value={quantity}
            onChange={(e) => setQuantity(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="addon-price">Price, $ ex GST</label>
          <input
            id="addon-price"
            inputMode="decimal"
            required
            value={price}
            onChange={(e) => setPrice(e.target.value)}
            aria-describedby="addon-price-inc"
          />
          <p id="addon-price-inc" className="muted small">
            {cents == null ? 'Not a valid amount' : `${formatMoney(cents + gstOf(cents))} inc GST`}
          </p>
        </div>
        <div className="field checkbox">
          <input id="addon-recurring" type="checkbox" checked={recurring} onChange={(e) => setRecurring(e.target.checked)} />
          <label htmlFor="addon-recurring">Charged every month (otherwise one-off)</label>
        </div>
        <div className="field checkbox">
          <input id="addon-active" type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} />
          <label htmlFor="addon-active">Active (on sale)</label>
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save add-on'}
          </button>
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
        </div>
      </form>
    </section>
  );
}
