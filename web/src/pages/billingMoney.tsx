import { useEffect, useMemo, useState, type FormEvent, type ReactNode } from 'react';
import { api, can, canEditPricing, errorMessage, formatDate, formatDay, formatMoney, P, parseDollars, type Me } from '../api';
import {
  bucketLabels,
  buckets,
  exportKinds,
  statusTones,
  type AccountMoney,
  type BillingInvoice,
  type Bucket,
  type CreditNote,
  type Dispute,
  type InvoicePage,
  type MoneyOverview,
  type MoneyRequest,
  type MoneyResult,
  type MoneySettings,
  type Outstanding,
  type OutstandingRow,
  type Payment,
  type Refund,
} from './billingMoneyApi';
import {
  BmDrawer,
  BmFacts,
  BmFilterBar,
  BmHead,
  BmNotice,
  BmTiles,
  includesText,
  rowOpen,
  sumCents,
  useStoredState,
  type TileSpec,
} from './billingMoneyUi';
import { EmptyState, FilterChips, Pager, SearchBox, SkeletonRows, useDebounced, useInlineConfirm } from './coreUi';

// ---------- Shared bits ----------

function Notice({ error, message }: { error: string | null; message: string | null }) {
  return <BmNotice error={error} message={message} />;
}

/** A table with a sticky header and skeleton rows while it loads. Head cells can be marked as numbers with a leading "#". */
function Table({ head, children, loading, label }: { head: string[]; children: ReactNode; loading?: boolean; label?: string }) {
  return (
    <div className="bm-table-wrap">
      <table className="responsive core-table" aria-label={label}>
        <thead>
          <tr>
            {head.map((h, i) => {
              const num = h.startsWith('#');
              const text = num ? h.slice(1) : h;
              return (
                <th key={i} scope="col" className={num ? 'num' : undefined}>
                  {text || <span className="visually-hidden">Actions</span>}
                </th>
              );
            })}
          </tr>
        </thead>
        {loading ? <SkeletonRows columns={head.length} /> : <tbody>{children}</tbody>}
      </table>
    </div>
  );
}

function accountLink(id: string | null, name: string | null) {
  return id ? <a href={`#/billing/accounts/${id}`}>{name || 'Unknown practice'}</a> : <span>{name || 'Not matched'}</span>;
}

const invoiceStatusLabels: Record<string, string> = {
  draft: 'Draft',
  open: 'Unpaid',
  paid: 'Paid',
  void: 'Cancelled',
  uncollectible: 'Written off',
};

function InvoiceStatus({ invoice }: { invoice: BillingInvoice }) {
  const tone = invoice.status === 'paid' ? 'ok' : invoice.status === 'open' ? 'warn' : 'neutral';
  return (
    <span className="bm-badges">
      <span className={`badge ${tone}`}>{invoiceStatusLabels[invoice.status] ?? invoice.status}</span>
      {invoice.disputed && <span className="badge bad">Disputed</span>}
      {invoice.refunded > 0 && <span className="badge neutral">{formatMoney(invoice.refunded)} refunded</span>}
    </span>
  );
}

function SourceBadge({ source }: { source: string }) {
  return <span className="badge neutral">{source === 'zoho' ? 'Zoho' : 'Stripe'}</span>;
}

function invoiceLink(url: string | null, label: string) {
  return url ? (
    <a href={url} target="_blank" rel="noreferrer">
      {label}
    </a>
  ) : (
    label
  );
}

const sourceOptions = (counts?: { all: number; stripe: number; zoho: number } | null) => [
  { value: '', label: 'Stripe and Zoho', count: counts?.all ?? null },
  { value: 'stripe', label: 'Stripe', count: counts?.stripe ?? null },
  { value: 'zoho', label: 'Zoho', count: counts?.zoho ?? null },
];

function money(cents: number) {
  return <span className="bm-num">{formatMoney(cents)}</span>;
}

// ---------- Invoices ----------

const invoiceStatuses: { value: string; label: string; tone: TileSpec['tone']; note: string }[] = [
  { value: '', label: 'All invoices', tone: 'accent', note: 'Stripe and Zoho' },
  { value: 'open', label: 'Unpaid', tone: 'warn', note: 'Still owed' },
  { value: 'paid', label: 'Paid', tone: 'ok', note: 'Paid in full' },
  { value: 'void', label: 'Cancelled', tone: 'neutral', note: 'Voided, nothing owed' },
  { value: 'uncollectible', label: 'Written off', tone: 'bad', note: 'Not going to be paid' },
];

export function InvoicesView() {
  const [search, setSearch] = useStoredState('invoices.search', '');
  const term = useDebounced(search);
  const [status, setStatus] = useStoredState('invoices.status', '');
  const [source, setSource] = useStoredState('invoices.source', '');
  const [page, setPage] = useState(1);
  const [data, setData] = useState<InvoicePage | null>(null);
  const [counts, setCounts] = useState<Record<string, number> | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<BillingInvoice | null>(null);

  useEffect(() => {
    const q = new URLSearchParams({ page: String(page) });
    if (term.trim()) q.set('search', term.trim());
    if (status) q.set('status', status);
    if (source) q.set('source', source);
    setData(null);
    api<InvoicePage>(`/api/billing/invoices?${q}`)
      .then(setData)
      .catch((e) => setError(errorMessage(e)));
  }, [term, status, source, page]);

  // How many invoices have each status (for the tiles), with the same search and source.
  useEffect(() => {
    let cancelled = false;
    Promise.all(
      invoiceStatuses.map((s) => {
        const q = new URLSearchParams({ page: '1' });
        if (term.trim()) q.set('search', term.trim());
        if (s.value) q.set('status', s.value);
        if (source) q.set('source', source);
        return api<InvoicePage>(`/api/billing/invoices?${q}`).then((r) => [s.value, r.total] as const);
      }),
    )
      .then((pairs) => !cancelled && setCounts(Object.fromEntries(pairs)))
      .catch(() => !cancelled && setCounts(null));
    return () => {
      cancelled = true;
    };
  }, [term, source]);

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const filtered = search.trim() !== '' || status !== '' || source !== '';
  function clear() {
    setSearch('');
    setStatus('');
    setSource('');
    setPage(1);
  }

  return (
    <div className="bm">
      <BmTiles
        label="Invoices by status"
        columns={5}
        tiles={invoiceStatuses.map((s) => ({
          id: s.value || 'all',
          label: s.label,
          tone: s.tone,
          value: counts ? counts[s.value].toLocaleString('en-AU') : '…',
          note: s.value === '' && source ? `From ${source === 'zoho' ? 'Zoho' : 'Stripe'}` : s.note,
          pressed: status === s.value,
          onClick: () => {
            setPage(1);
            setStatus(s.value);
          },
        }))}
      />
      <section className="card bm-list" aria-labelledby="invoices-heading">
        <div className="bm-list-head">
          <BmHead
            id="invoices-heading"
            title="Invoices"
            sub="One history: Stripe invoices and the ones brought over from Zoho. Click an invoice to see its amounts."
            actions={
              <a className="button secondary" href="#/billing/export">
                Export for the accountant
              </a>
            }
          />
        </div>
        <BmFilterBar active={filtered} onClear={clear} end={data && <span className="bm-count">{data.total.toLocaleString('en-AU')} invoices</span>}>
          <SearchBox id="invoice-search" value={search} onChange={(v) => (setPage(1), setSearch(v))} label="Search invoices" placeholder="Practice or invoice number" />
          <FilterChips label="Where from" value={source} onChange={(v) => (setPage(1), setSource(v))} options={sourceOptions()} />
        </BmFilterBar>
        <Notice error={error} message={null} />
        {data && data.items.length === 0 ? (
          <EmptyState title={filtered ? 'No invoices match' : 'No invoices yet'}>
            {filtered ? (
              <p>
                Try another search, or{' '}
                <button type="button" className="link" onClick={clear}>
                  clear the filters
                </button>
                .
              </p>
            ) : (
              <p>Invoices show here once Stripe bills a practice or Zoho invoices are brought over (Accounts, Move from Zoho).</p>
            )}
          </EmptyState>
        ) : (
          <Table head={['Date', 'Practice', 'Invoice', 'Kind', '#Total', '#Still owed', 'Status']} loading={!data} label="Invoices">
            {data?.items.map((i) => (
              <tr key={i.id} {...rowOpen(() => setOpen(i))} className={`bm-row${open?.id === i.id ? ' is-open' : ''}`}>
                <td data-label="Date" className="bm-nowrap">
                  {formatDay(i.date)}
                </td>
                <td data-label="Practice" className="bm-name">
                  {accountLink(i.accountId, i.practiceName)}
                </td>
                <td data-label="Invoice">
                  <button type="button" className="bm-open" onClick={() => setOpen(i)} aria-haspopup="dialog">
                    {i.number ?? i.id}
                  </button>
                  <span className="bm-sub">{i.source === 'zoho' ? 'From Zoho' : 'Stripe'}</span>
                </td>
                <td data-label="Kind">{i.kindLabel}</td>
                <td data-label="Total" className="num">
                  {formatMoney(i.totalIncGst)}
                </td>
                <td data-label="Still owed" className="num">
                  {i.amountRemaining > 0 ? formatMoney(i.amountRemaining) : '–'}
                </td>
                <td data-label="Status">
                  <InvoiceStatus invoice={i} />
                </td>
              </tr>
            ))}
          </Table>
        )}
        {data && pages > 1 && <Pager page={page} pages={pages} total={data.total} noun="invoices" onPage={setPage} />}
      </section>
      {open && <InvoiceDrawer invoice={open} onClose={() => setOpen(null)} />}
    </div>
  );
}

function InvoiceDrawer({ invoice: i, onClose }: { invoice: BillingInvoice; onClose: () => void }) {
  return (
    <BmDrawer title={`Invoice ${i.number ?? i.id}`} sub={<>{i.practiceName} · {i.kindLabel}</>} onClose={onClose}>
      <InvoiceStatus invoice={i} />
      <BmFacts
        items={[
          ['Practice', accountLink(i.accountId, i.practiceName)],
          ['Where from', i.source === 'zoho' ? 'Zoho (brought over)' : 'Stripe'],
          ['Dated', formatDay(i.date)],
          ['Due', formatDay(i.dueDate, 'No due date')],
          ['Paid on', formatDay(i.paidUtc, 'Not paid')],
          ['Before GST', money(i.amountExGst)],
          ['GST', money(i.gst)],
          ['Total', money(i.totalIncGst)],
          ['Paid', money(i.amountPaid)],
          ['Still owed', i.amountRemaining > 0 ? money(i.amountRemaining) : 'Nothing'],
          ['Refunded', i.refunded > 0 ? money(i.refunded) : 'Nothing'],
          ['Can still refund', i.refundable > 0 ? money(i.refundable) : 'Nothing'],
        ]}
      />
      <div className="row">
        {i.url && (
          <a className="button secondary" href={i.url} target="_blank" rel="noreferrer">
            Open the invoice
          </a>
        )}
        {i.accountId && (
          <a className="button secondary" href={`#/billing/accounts/${i.accountId}`}>
            Go to the practice’s billing
          </a>
        )}
      </div>
      <p className="muted small">
        {i.source === 'zoho'
          ? 'Zoho invoices are kept for history. Refunds and credits on them are handled outside the Back Office.'
          : 'Refunds, credit notes and reminders are on the practice’s billing page.'}
      </p>
    </BmDrawer>
  );
}

// ---------- Payments and refunds ----------

type MoneyList = 'payments' | 'refunds' | 'notes';

type MoneyDetail = { kind: 'payment'; item: Payment } | { kind: 'refund'; item: Refund } | { kind: 'note'; item: CreditNote };

function inThisMonth(iso: string): boolean {
  const d = new Date(iso);
  const now = new Date();
  return d.getFullYear() === now.getFullYear() && d.getMonth() === now.getMonth();
}

export function PaymentsView() {
  const [payments, setPayments] = useState<Payment[] | null>(null);
  const [refunds, setRefunds] = useState<Refund[] | null>(null);
  const [notes, setNotes] = useState<CreditNote[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [list, setList] = useStoredState<MoneyList>('payments.list', 'payments');
  const [search, setSearch] = useStoredState('payments.search', '');
  const [source, setSource] = useStoredState('payments.source', '');
  const [open, setOpen] = useState<MoneyDetail | null>(null);

  useEffect(() => {
    Promise.all([
      api<{ items: Payment[] }>('/api/billing/payments'),
      api<{ items: Refund[] }>('/api/billing/refunds'),
      api<{ items: CreditNote[] }>('/api/billing/credit-notes'),
    ])
      .then(([p, r, n]) => {
        setPayments(p.items);
        setRefunds(r.items);
        setNotes(n.items);
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);

  const refundsThisMonth = (refunds ?? []).filter((r) => inThisMonth(r.createdUtc));
  const tiles: TileSpec[] = [
    {
      id: 'payments',
      label: 'Payments received',
      value: payments ? formatMoney(sumCents(payments, (p) => p.amountCents)) : '…',
      note: payments ? `${payments.length} in the last 90 days` : 'Last 90 days',
      tone: 'ok',
    },
    {
      id: 'refunds',
      label: 'Refunds this month',
      value: refunds ? formatMoney(sumCents(refundsThisMonth, (r) => r.amountCents)) : '…',
      note: refunds ? `${refundsThisMonth.length} this month · ${refunds.length} in 90 days` : 'Last 90 days',
      tone: 'warn',
    },
    {
      id: 'notes',
      label: 'Credit notes',
      value: notes ? formatMoney(sumCents(notes, (n) => n.amountCents)) : '…',
      note: notes ? `${notes.length} in the last 90 days` : 'Last 90 days',
      tone: 'neutral',
    },
  ].map((t) => ({ ...t, pressed: list === t.id, onClick: () => setList(t.id as MoneyList) }) as TileSpec);

  const matchSource = (s: string) => !source || s === source;
  const shownPayments = (payments ?? []).filter((p) => matchSource(p.source) && includesText([p.practiceName, p.invoiceNumber, p.reference, p.method], search));
  const shownRefunds = (refunds ?? []).filter((r) => includesText([r.practiceName, r.invoiceNumber, r.reason, r.stripeRefundId], search));
  const shownNotes = (notes ?? []).filter((n) => matchSource(n.source) && includesText([n.practiceName, n.invoiceNumber, n.number, n.reason], search));
  const sourceCounts = (items: { source: string }[] | null) =>
    items ? { all: items.length, stripe: items.filter((i) => i.source !== 'zoho').length, zoho: items.filter((i) => i.source === 'zoho').length } : null;

  const filtered = search.trim() !== '' || source !== '';
  function clear() {
    setSearch('');
    setSource('');
  }
  const titles: Record<MoneyList, string> = { payments: 'Payments', refunds: 'Refunds', notes: 'Credit notes' };
  const subs: Record<MoneyList, string> = {
    payments: 'Money received in the last 90 days, from Stripe and Zoho.',
    refunds: 'Money paid back in the last 90 days. Refunds are made from a practice’s billing page.',
    notes: 'Credit notes made in the last 90 days: lowering what a practice owes, paying back, or credit for the next invoice.',
  };
  const loading = !payments && !error;
  const emptyFor = (what: string) =>
    filtered ? (
      <EmptyState title={`No ${what} match`}>
        <p>
          Try another search, or{' '}
          <button type="button" className="link" onClick={clear}>
            clear the filters
          </button>
          .
        </p>
      </EmptyState>
    ) : (
      <EmptyState icon="billing" title={`No ${what} in the last 90 days`}>
        <p>
          {what === 'payments'
            ? 'Payments show here as practices pay their Stripe invoices, or once Zoho payments are brought over.'
            : what === 'refunds'
              ? 'To refund a practice, open its billing page and choose Refund on the invoice.'
              : 'To make a credit note, open a practice’s billing page and choose Credit note.'}
        </p>
      </EmptyState>
    );

  return (
    <div className="bm">
      <BmTiles label="Money in and out" columns={3} tiles={tiles} />
      <section className="card bm-list" aria-labelledby="money-list-heading">
        <div className="bm-list-head">
          <BmHead
            id="money-list-heading"
            title={titles[list]}
            sub={subs[list]}
            actions={
              <div className="bm-seg" role="group" aria-label="Show">
                {(Object.keys(titles) as MoneyList[]).map((k) => (
                  <button key={k} type="button" aria-pressed={list === k} onClick={() => setList(k)}>
                    {titles[k]}
                  </button>
                ))}
              </div>
            }
          />
        </div>
        <BmFilterBar active={filtered} onClear={clear}>
          <SearchBox id="money-search" value={search} onChange={setSearch} label={`Search ${titles[list].toLowerCase()}`} placeholder="Practice or invoice number" />
          {list !== 'refunds' && (
            <FilterChips label="Where from" value={source} onChange={setSource} options={sourceOptions(sourceCounts(list === 'payments' ? payments : notes))} />
          )}
        </BmFilterBar>
        <Notice error={error} message={null} />

        {list === 'payments' &&
          (payments && shownPayments.length === 0 ? (
            emptyFor('payments')
          ) : (
            <Table head={['Date', 'Practice', 'Invoice', '#Amount', 'How', 'Where from']} loading={loading} label="Payments">
              {shownPayments.map((p, i) => (
                <tr key={i} {...rowOpen(() => setOpen({ kind: 'payment', item: p }))}>
                  <td data-label="Date" className="bm-nowrap">
                    <button type="button" className="bm-open" onClick={() => setOpen({ kind: 'payment', item: p })} aria-haspopup="dialog">
                      {formatDay(p.date)}
                    </button>
                  </td>
                  <td data-label="Practice" className="bm-name">
                    {accountLink(p.accountId, p.practiceName)}
                  </td>
                  <td data-label="Invoice" className="bm-nowrap">
                    {p.invoiceNumber ?? '–'}
                  </td>
                  <td data-label="Amount" className="num">
                    {formatMoney(p.amountCents)}
                  </td>
                  <td data-label="How">{p.method ?? '–'}</td>
                  <td data-label="Where from">
                    <SourceBadge source={p.source} />
                  </td>
                </tr>
              ))}
            </Table>
          ))}

        {list === 'refunds' &&
          (refunds && shownRefunds.length === 0 ? (
            emptyFor('refunds')
          ) : (
            <Table head={['Date', 'Practice', 'Invoice', '#Amount', 'Status', 'Reason']} loading={loading} label="Refunds">
              {shownRefunds.map((r) => (
                <tr key={r.id} {...rowOpen(() => setOpen({ kind: 'refund', item: r }))}>
                  <td data-label="Date" className="bm-nowrap">
                    <button type="button" className="bm-open" onClick={() => setOpen({ kind: 'refund', item: r })} aria-haspopup="dialog">
                      {formatDay(r.createdUtc)}
                    </button>
                  </td>
                  <td data-label="Practice" className="bm-name">
                    {accountLink(r.accountId, r.practiceName)}
                  </td>
                  <td data-label="Invoice" className="bm-nowrap">
                    {r.invoiceNumber ?? '–'}
                  </td>
                  <td data-label="Amount" className="num">
                    {formatMoney(r.amountCents)}
                  </td>
                  <td data-label="Status">
                    <span className={`badge ${r.status === 'succeeded' ? 'ok' : r.status === 'failed' ? 'bad' : 'neutral'}`}>{r.status}</span>
                  </td>
                  <td data-label="Reason" className="bm-wide">
                    {r.reason ?? '–'}
                  </td>
                </tr>
              ))}
            </Table>
          ))}

        {list === 'notes' &&
          (notes && shownNotes.length === 0 ? (
            emptyFor('credit notes')
          ) : (
            <Table head={['Date', 'Practice', 'Number', 'Invoice', '#Amount', 'Type']} loading={loading} label="Credit notes">
              {shownNotes.map((n) => (
                <tr key={`${n.source}-${n.id}`} {...rowOpen(() => setOpen({ kind: 'note', item: n }))}>
                  <td data-label="Date" className="bm-nowrap">
                    {formatDay(n.createdUtc)}
                  </td>
                  <td data-label="Practice" className="bm-name">
                    {accountLink(n.accountId, n.practiceName)}
                  </td>
                  <td data-label="Number">
                    <button type="button" className="bm-open" onClick={() => setOpen({ kind: 'note', item: n })} aria-haspopup="dialog">
                      {n.number ?? 'No number'}
                    </button>
                    <span className="bm-sub">{n.source === 'zoho' ? 'From Zoho' : 'Stripe'}</span>
                  </td>
                  <td data-label="Invoice" className="bm-nowrap">
                    {n.invoiceNumber ?? '–'}
                  </td>
                  <td data-label="Amount" className="num">
                    {formatMoney(n.amountCents)}
                  </td>
                  <td data-label="Type">{modeLabel(n.mode)}</td>
                </tr>
              ))}
            </Table>
          ))}
      </section>
      {open && <MoneyDetailDrawer detail={open} onClose={() => setOpen(null)} />}
    </div>
  );
}

function MoneyDetailDrawer({ detail, onClose }: { detail: MoneyDetail; onClose: () => void }) {
  if (detail.kind === 'payment') {
    const p = detail.item;
    return (
      <BmDrawer title={`Payment of ${formatMoney(p.amountCents)}`} sub={`${p.practiceName} · ${formatDay(p.date)}`} onClose={onClose}>
        <BmFacts
          items={[
            ['Practice', accountLink(p.accountId, p.practiceName)],
            ['Date', formatDay(p.date)],
            ['Amount', money(p.amountCents)],
            ['Invoice', p.invoiceNumber ?? 'None'],
            ['How', p.method ?? 'Not recorded'],
            ['Reference', p.reference ?? 'None'],
            ['Where from', p.source === 'zoho' ? 'Zoho' : 'Stripe'],
          ]}
        />
        <a className="button secondary" href={`#/billing/accounts/${p.accountId}`}>
          Go to the practice’s billing
        </a>
      </BmDrawer>
    );
  }
  if (detail.kind === 'refund') {
    const r = detail.item;
    return (
      <BmDrawer title={`Refund of ${formatMoney(r.amountCents)}`} sub={`${r.practiceName} · ${formatDay(r.createdUtc)}`} onClose={onClose}>
        <BmFacts
          items={[
            ['Practice', accountLink(r.accountId, r.practiceName)],
            ['Made', formatDate(r.createdUtc)],
            ['Amount', money(r.amountCents)],
            ['Invoice', r.invoiceNumber ?? 'None'],
            ['Status', r.status],
            ['Stripe refund', <code key="id">{r.stripeRefundId}</code>],
            ['Money request', r.moneyRequestId != null ? `#${r.moneyRequestId}` : 'None'],
          ]}
        />
        <div>
          <h3>Reason</h3>
          <p>{r.reason ?? 'No reason given.'}</p>
        </div>
        <a className="button secondary" href={`#/billing/accounts/${r.accountId}`}>
          Go to the practice’s billing
        </a>
      </BmDrawer>
    );
  }
  const n = detail.item;
  return (
    <BmDrawer title={`Credit note ${n.number ?? ''}`.trim()} sub={`${n.practiceName} · ${formatDay(n.createdUtc)}`} onClose={onClose}>
      <BmFacts
        items={[
          ['Practice', accountLink(n.accountId, n.practiceName)],
          ['Made', formatDate(n.createdUtc)],
          ['Amount', money(n.amountCents)],
          ['Invoice', n.invoiceNumber ?? 'None'],
          ['Type', modeLabel(n.mode)],
          ['Status', n.status],
          ['Where from', n.source === 'zoho' ? 'Zoho' : 'Stripe'],
          ['Money request', n.moneyRequestId != null ? `#${n.moneyRequestId}` : 'None'],
        ]}
      />
      <div>
        <h3>Reason</h3>
        <p>{n.reason ?? 'No reason given.'}</p>
      </div>
      <a className="button secondary" href={`#/billing/accounts/${n.accountId}`}>
        Go to the practice’s billing
      </a>
    </BmDrawer>
  );
}

function modeLabel(mode: string): string {
  return mode === 'reduce' ? 'Lowers what they owe' : mode === 'refund' ? 'Paid back' : 'Credit for next invoice';
}

// ---------- Unpaid invoices ----------

const bucketTones: Record<Bucket, TileSpec['tone']> = {
  current: 'neutral',
  '1-30': 'warn',
  '31-60': 'warn',
  '61-90': 'bad',
  '90+': 'bad',
};

export function OutstandingView({ me }: { me: Me }) {
  const [bucket, setBucket] = useStoredState<Bucket | ''>('outstanding.bucket', '');
  const [search, setSearch] = useStoredState('outstanding.search', '');
  const term = useDebounced(search);
  const [data, setData] = useState<Outstanding | null>(null);
  const [all, setAll] = useState<Outstanding | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [open, setOpen] = useState<OutstandingRow | null>(null);
  const canRemind = can(me, P.outstandingEdit);

  function query() {
    const q = new URLSearchParams();
    if (bucket) q.set('bucket', bucket);
    if (term.trim()) q.set('search', term.trim());
    return q.toString();
  }

  async function load() {
    try {
      const shown = await api<Outstanding>(`/api/billing/outstanding?${query()}`);
      setData(shown);
      // The tiles always show every bucket, so they come from the list without the bucket filter.
      if (!bucket) setAll(shown);
      else {
        const q = new URLSearchParams();
        if (term.trim()) q.set('search', term.trim());
        setAll(await api<Outstanding>(`/api/billing/outstanding?${q}`));
      }
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, [bucket, term]);

  async function run(key: string, work: () => Promise<{ message: string }>) {
    setBusy(key);
    setError(null);
    setMessage(null);
    try {
      setMessage((await work()).message);
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  const remind = (r: OutstandingRow) => run(r.id, () => api<{ message: string }>(`/api/billing/outstanding/${r.rowId}/remind`, { method: 'POST' }));
  const canRemindRow = (r: OutstandingRow) => canRemind && r.rowId != null && !r.disputed;
  const totalCount = all ? buckets.reduce((t, b) => t + (all.bucketCounts[b] ?? 0), 0) : 0;
  const lateCents = all ? buckets.filter((b) => b !== 'current').reduce((t, b) => t + (all.bucketCents[b] ?? 0), 0) : 0;

  const tiles: TileSpec[] = [
    {
      id: 'all',
      label: 'All unpaid',
      value: all ? formatMoney(all.totalCents) : '…',
      note: all ? `${totalCount} invoice${totalCount === 1 ? '' : 's'}${lateCents > 0 ? `, ${formatMoney(lateCents)} late` : ''}` : undefined,
      tone: 'accent',
      pressed: bucket === '',
      onClick: () => setBucket(''),
    },
    ...buckets.map((b) => ({
      id: b,
      label: bucketLabels[b],
      value: all ? formatMoney(all.bucketCents[b] ?? 0) : '…',
      note: all ? `${all.bucketCounts[b] ?? 0} invoice${(all.bucketCounts[b] ?? 0) === 1 ? '' : 's'}` : undefined,
      tone: bucketTones[b],
      pressed: bucket === b,
      onClick: () => setBucket(bucket === b ? '' : b),
    })),
  ];

  const filtered = bucket !== '' || search.trim() !== '';
  function clear() {
    setBucket('');
    setSearch('');
  }

  return (
    <div className="bm">
      <BmTiles label="Unpaid invoices by how late they are" columns={6} tiles={tiles} />
      <section className="card bm-list" aria-labelledby="outstanding-heading">
        <div className="bm-list-head">
          <BmHead
            id="outstanding-heading"
            title={bucket ? `Unpaid: ${bucketLabels[bucket].toLowerCase()}` : 'Unpaid invoices'}
            sub={
              data
                ? `Reminders go out ${data.reminderDays.length ? `${data.reminderDays.join(', ')} days after the due date` : 'never (turned off)'}. Disputed invoices get no reminders.`
                : 'Loading…'
            }
            actions={
              <>
                <a className="button secondary" href={`/api/billing/outstanding.csv?${query()}`} download>
                  Download CSV
                </a>
                {canRemind && (
                  <button
                    type="button"
                    className="primary"
                    disabled={busy !== null}
                    onClick={() =>
                      run('run', async () => {
                        const r = await api<{ checked: number; sent: number; failed: number; skipped: number }>('/api/billing/reminders/run', { method: 'POST' });
                        return { message: `Checked ${r.checked} unpaid invoices. Sent ${r.sent} reminders${r.failed ? `, ${r.failed} failed` : ''}.` };
                      })
                    }
                  >
                    {busy === 'run' ? 'Sending…' : 'Send due reminders now'}
                  </button>
                )}
              </>
            }
          />
        </div>
        <BmFilterBar active={filtered} onClear={clear} end={data && <span className="bm-count">{data.items.length} shown</span>}>
          <SearchBox id="outstanding-search" value={search} onChange={setSearch} label="Search unpaid invoices" placeholder="Practice, customer number or invoice" />
        </BmFilterBar>
        <Notice error={error} message={message} />
        {data && data.items.length === 0 ? (
          <EmptyState icon="check" title={filtered ? 'Nothing unpaid here' : 'Nothing unpaid'}>
            {filtered ? (
              <p>
                Every invoice in this view is paid.{' '}
                <button type="button" className="link" onClick={clear}>
                  Show all unpaid invoices
                </button>
              </p>
            ) : (
              <p>Every invoice is paid. Unpaid Stripe and Zoho invoices show here with how late they are.</p>
            )}
          </EmptyState>
        ) : (
          <Table head={['Practice', 'Invoice', '#Still owed', 'Due', 'Payment tries', 'Last reminder', '']} loading={!data} label="Unpaid invoices">
            {data?.items.map((r) => (
              <tr key={r.id} {...rowOpen(() => setOpen(r))} className={`bm-row${open?.id === r.id ? ' is-open' : ''}`}>
                <td data-label="Practice" className="bm-name">
                  {accountLink(r.accountId, r.practiceName)}
                  <span className="bm-sub">
                    {r.accountStatusLabel}
                    {r.disputed && (
                      <>
                        {' '}
                        <span className="badge bad">Disputed</span>
                      </>
                    )}
                  </span>
                </td>
                <td data-label="Invoice">
                  <button type="button" className="bm-open" onClick={() => setOpen(r)} aria-haspopup="dialog">
                    {r.number ?? r.id}
                  </button>
                  <span className="bm-sub">{r.source === 'zoho' ? 'From Zoho' : 'Stripe'}</span>
                </td>
                <td data-label="Still owed" className="num">
                  {formatMoney(r.amountRemaining)}
                </td>
                <td data-label="Due" className="bm-nowrap">
                  {formatDay(r.dueOn)}
                  <span className="bm-sub">
                    {r.daysOverdue > 0 ? (
                      <span className={`badge ${r.daysOverdue > 60 ? 'bad' : 'warn'}`}>{r.daysOverdue} days late</span>
                    ) : (
                      'Not due yet'
                    )}
                  </span>
                </td>
                <td data-label="Payment tries">
                  {r.attempts}
                  {r.nextRetryUtc && <span className="bm-sub">next {formatDay(r.nextRetryUtc)}</span>}
                </td>
                <td data-label="Last reminder" className="bm-nowrap">
                  {r.lastReminderUtc ? formatDay(r.lastReminderUtc) : <span className="muted">None</span>}
                </td>
                <td data-label="">
                  <div className="bm-row-actions">
                    {canRemindRow(r) && (
                      <button type="button" className="secondary small" disabled={busy !== null} onClick={() => remind(r)}>
                        {busy === r.id ? 'Sending…' : 'Send reminder'}
                      </button>
                    )}
                    {r.source === 'zoho' && <span className="muted small">Zoho: collect by hand</span>}
                  </div>
                </td>
              </tr>
            ))}
          </Table>
        )}
      </section>
      {open && (
        <BmDrawer title={`Invoice ${open.number ?? open.id}`} sub={open.practiceName} onClose={() => setOpen(null)}>
          <span className="bm-badges">
            {open.daysOverdue > 0 ? <span className="badge warn">{open.daysOverdue} days late</span> : <span className="badge neutral">Not yet due</span>}
            {open.disputed && <span className="badge bad">Disputed</span>}
            <SourceBadge source={open.source} />
          </span>
          <BmFacts
            items={[
              ['Practice', accountLink(open.accountId, open.practiceName)],
              ['Customer number', open.orgNumber ?? 'None'],
              ['Account status', open.accountStatusLabel],
              ['Still owed', money(open.amountRemaining)],
              ['Invoice total', money(open.total)],
              ['Due', formatDay(open.dueOn)],
              ['How late', bucketLabels[open.bucket]],
              ['Payment tries', `${open.attempts}${open.nextRetryUtc ? `, next ${formatDay(open.nextRetryUtc)}` : ''}`],
              ['Last reminder', open.lastReminderUtc ? formatDate(open.lastReminderUtc) : 'None sent'],
            ]}
          />
          <Notice error={error} message={message} />
          <div className="row">
            {canRemindRow(open) && (
              <button type="button" className="primary" disabled={busy !== null} onClick={() => remind(open)}>
                {busy === open.id ? 'Sending…' : 'Send reminder'}
              </button>
            )}
            {open.url && (
              <a className="button secondary" href={open.url} target="_blank" rel="noreferrer">
                Open the invoice
              </a>
            )}
            <a className="button secondary" href={`#/billing/accounts/${open.accountId}`}>
              Go to the practice’s billing
            </a>
          </div>
          {open.disputed && <p className="muted small">No reminders go out while a payment is disputed.</p>}
          {open.source === 'zoho' && <p className="muted small">This is a Zoho invoice: collect it by hand.</p>}
        </BmDrawer>
      )}
    </div>
  );
}

// ---------- Approvals ----------

export function ApprovalsView({ me }: { me: Me }) {
  const [filter, setFilter] = useStoredState('approvals.filter', 'pending_approval');
  const [search, setSearch] = useStoredState('approvals.search', '');
  const [items, setItems] = useState<MoneyRequest[] | null>(null);
  const [overview, setOverview] = useState<MoneyOverview | null>(null);
  const [settings, setSettings] = useState<MoneySettings | null>(null);
  const [showRules, setShowRules] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const canEditRules = canEditPricing(me);

  async function load() {
    try {
      const q = filter === 'mine' ? 'mine=true' : filter ? `status=${filter}` : '';
      setItems((await api<{ items: MoneyRequest[] }>(`/api/billing/money-requests?${q}`)).items);
      setOverview(await api<MoneyOverview>('/api/billing/money-overview'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    setItems(null);
    void load();
  }, [filter]);

  useEffect(() => {
    api<MoneySettings>('/api/billing/money-settings')
      .then(setSettings)
      .catch(() => setSettings(null));
  }, [showRules]);

  const tiles: TileSpec[] = [
    {
      id: 'pending_approval',
      label: 'Waiting for approval',
      value: overview ? overview.pendingApprovals : '…',
      note: overview ? `${overview.waitingForMe} you can approve` : undefined,
      tone: 'warn',
    },
    { id: 'failed', label: 'Didn’t go through', value: overview ? overview.failed : '…', note: 'Try again or cancel', tone: 'bad' },
    { id: 'mine', label: 'Asked for by me', value: overview ? overview.myPending : '…', note: 'Still waiting', tone: 'accent' },
    { id: '', label: 'All requests', value: <span className="bm-quiet">Every request</span>, note: 'Done, rejected and cancelled too', tone: 'neutral' },
  ].map((t) => ({ ...t, pressed: filter === t.id, onClick: () => setFilter(t.id) }) as TileSpec);

  const shown = (items ?? []).filter((r) => includesText([r.practiceName, r.summary, r.kindLabel, r.reason, r.requestedByName], search));
  const labels: Record<string, string> = { pending_approval: 'Waiting for approval', failed: 'Didn’t go through', mine: 'Asked for by me', '': 'All requests' };

  return (
    <div className="bm">
      <BmTiles label="Money requests" columns={4} tiles={tiles} />
      <section className="card bm-list" aria-labelledby="approvals-heading">
        <div className="bm-list-head">
          <BmHead
            id="approvals-heading"
            title={labels[filter] ?? 'Money requests'}
            sub={
              <>
                A refund, credit, charge or discount over {settings ? formatMoney(settings.approvalThresholdCents) : 'the approval limit'} (including GST) waits for a
                second person. Nobody approves their own.
              </>
            }
            actions={
              canEditRules ? (
                <button type="button" className="secondary" onClick={() => setShowRules(true)} aria-haspopup="dialog">
                  Money rules
                </button>
              ) : undefined
            }
          />
        </div>
        <BmFilterBar active={search.trim() !== ''} onClear={() => setSearch('')} end={items && <span className="bm-count">{shown.length} shown</span>}>
          <SearchBox id="approvals-search" value={search} onChange={setSearch} label="Search money requests" placeholder="Practice, what or who asked" />
        </BmFilterBar>
        <Notice error={error} message={message} />
        <RequestList
          items={items ? shown : null}
          onChanged={(text) => {
            setMessage(text);
            void load();
          }}
          onError={setError}
          empty={
            search.trim()
              ? 'No requests match the search.'
              : filter === 'pending_approval'
                ? 'Nothing is waiting for approval.'
                : filter === 'failed'
                  ? 'Every approved request went through.'
                  : 'No requests here.'
          }
          emptyHint={
            filter === 'pending_approval' && !search.trim()
              ? 'Requests over the limit show here. Make one from a practice’s billing page: Refund, Credit note, One-off charge or Adjust credits.'
              : undefined
          }
          showPractice
        />
      </section>
      {showRules && (
        <BmDrawer title="Money rules" sub="The approval limit, credit values, reminder days and Xero account codes." onClose={() => setShowRules(false)}>
          <MoneySettingsCard me={me} bare />
        </BmDrawer>
      )}
    </div>
  );
}

export function RequestList({
  items,
  onChanged,
  onError,
  empty,
  emptyHint,
  showPractice,
}: {
  items: MoneyRequest[] | null;
  onChanged: (message: string) => void;
  onError: (message: string | null) => void;
  empty: string;
  emptyHint?: string;
  showPractice?: boolean;
}) {
  const [busy, setBusy] = useState<number | null>(null);
  const [rejecting, setRejecting] = useState<number | null>(null);
  const [why, setWhy] = useState('');
  const [ask, confirmUi] = useInlineConfirm();

  async function act(r: MoneyRequest, action: 'approve' | 'reject' | 'cancel' | 'retry', body?: unknown) {
    if (action === 'approve' && !(await ask(`Approve: ${r.summary} for ${r.practiceName}? It runs straight away.`, { confirmLabel: 'Approve' }))) return;
    setBusy(r.id);
    onError(null);
    try {
      const result = await api<MoneyResult>(`/api/billing/money-requests/${r.id}/${action}`, { method: 'POST', body: body ?? {} });
      setRejecting(null);
      setWhy('');
      onChanged(result.message);
    } catch (e) {
      onError(errorMessage(e));
      onChanged('');
    } finally {
      setBusy(null);
    }
  }

  if (!items) return <Table head={['Asked', 'What', 'Status', '']} loading>{null}</Table>;
  if (items.length === 0)
    return (
      <EmptyState icon="check" title={empty}>
        {emptyHint && <p>{emptyHint}</p>}
      </EmptyState>
    );
  return (
    <>
      {confirmUi && <div className="bm-confirm-slot">{confirmUi}</div>}
      <ul className="bm-requests" aria-label="Money requests">
        {items.map((r) => (
          <li key={r.id} className="bm-request">
            <div className="bm-request-main">
              <p className="bm-request-title">
                <span>{r.kindLabel}</span>
                <span className={`badge ${statusTones[r.status]}`}>{r.statusLabel}</span>
                {showPractice && <span className="muted">for {accountLink(r.accountId, r.practiceName)}</span>}
              </p>
              <p className="bm-request-reason">{r.summary}</p>
              <p className="bm-request-meta">
                Asked {formatDate(r.requestedUtc)} by {r.requestedByName}
                {r.mine ? ' (you)' : ''}
                {r.decidedByName && (
                  <>
                    {' · '}
                    {r.status === 'rejected' ? 'Rejected' : 'Approved'} by {r.decidedByName}
                    {r.decidedUtc ? ` ${formatDate(r.decidedUtc)}` : ''}
                  </>
                )}
              </p>
              <p className="bm-request-meta">Reason: {r.reason}</p>
              {r.rejectReason && <p className="bm-request-meta">Why rejected: {r.rejectReason}</p>}
              {r.outcome && <p className="bm-request-reason">{r.outcome}</p>}
            </div>
            <div className="bm-request-side">
              {r.amountCents > 0 && <strong className="bm-request-amount">{formatMoney(r.amountCents)}</strong>}
              <div className="bm-row-actions">
                {r.canApprove && (
                  <button type="button" className="primary small" disabled={busy !== null} onClick={() => act(r, 'approve')}>
                    {busy === r.id ? 'Working…' : 'Approve'}
                  </button>
                )}
                {r.canApprove && rejecting !== r.id && (
                  <button type="button" className="secondary small" disabled={busy !== null} onClick={() => setRejecting(r.id)}>
                    Reject
                  </button>
                )}
                {r.canRetry && (
                  <button type="button" className="secondary small" disabled={busy !== null} onClick={() => act(r, 'retry')}>
                    {busy === r.id ? 'Trying…' : 'Try again'}
                  </button>
                )}
                {r.canCancel && (
                  <button type="button" className="secondary small" disabled={busy !== null} onClick={() => act(r, 'cancel')}>
                    Cancel request
                  </button>
                )}
              </div>
            </div>
            {rejecting === r.id && (
              <form
                className="bm-request-reject"
                onSubmit={(e) => {
                  e.preventDefault();
                  void act(r, 'reject', { reason: why.trim() });
                }}
              >
                <label htmlFor={`why-${r.id}`}>Why are you rejecting it?</label>
                <textarea id={`why-${r.id}`} rows={2} maxLength={500} required value={why} onChange={(e) => setWhy(e.target.value)} autoFocus />
                <div className="row">
                  <button type="submit" className="primary small" disabled={busy !== null || !why.trim()}>
                    {busy === r.id ? 'Rejecting…' : 'Reject'}
                  </button>
                  <button type="button" className="secondary small" onClick={() => setRejecting(null)}>
                    Keep it
                  </button>
                </div>
              </form>
            )}
          </li>
        ))}
      </ul>
    </>
  );
}

// ---------- Money settings ----------

export function MoneySettingsCard({ me, bare }: { me: Me; bare?: boolean }) {
  const [s, setS] = useState<MoneySettings | null>(null);
  const [limit, setLimit] = useState('');
  const [ai, setAi] = useState('');
  const [sms, setSms] = useState('');
  const [days, setDays] = useState('');
  const [codes, setCodes] = useState(['', '', '']);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const canEdit = canEditPricing(me);

  function show(v: MoneySettings) {
    setS(v);
    setLimit((v.approvalThresholdCents / 100).toFixed(2));
    setAi(String(v.aiCreditCents));
    setSms(String(v.smsCreditCents));
    setDays(v.reminderDays.join(', '));
    setCodes([v.accountCodeSubscription, v.accountCodeCredits, v.accountCodeOneOff]);
  }

  useEffect(() => {
    api<MoneySettings>('/api/billing/money-settings').then(show).catch((e) => setError(errorMessage(e)));
  }, []);

  async function save(event: FormEvent) {
    event.preventDefault();
    const cents = parseDollars(limit);
    if (cents == null) return setError('Enter the approval limit in dollars, for example 200.');
    const dayList = days.trim() === '' ? [] : days.split(/[,\s]+/).filter(Boolean).map((d) => parseInt(d, 10));
    if (dayList.some((d) => Number.isNaN(d))) return setError('Enter reminder days as numbers, for example 1, 7, 14.');
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const v = await api<MoneySettings>('/api/billing/money-settings', {
        method: 'PUT',
        body: {
          approvalThresholdCents: cents,
          aiCreditCents: parseInt(ai, 10),
          smsCreditCents: parseInt(sms, 10),
          reminderDays: dayList,
          accountCodeSubscription: codes[0],
          accountCodeCredits: codes[1],
          accountCodeOneOff: codes[2],
        },
      });
      show(v);
      setMessage(v.message ?? 'Saved.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (!s) return <Notice error={error} message={null} />;
  if (!canEdit)
    return (
      <p className="notice">
        Approval limit: {formatMoney(s.approvalThresholdCents)} including GST. Anything bigger needs a second person.
      </p>
    );
  const form = (
    <form className="grid-form" onSubmit={save}>
      <div className="field">
        <label htmlFor="ms-limit">Approval limit ($, including GST)</label>
        <input id="ms-limit" inputMode="decimal" value={limit} onChange={(e) => setLimit(e.target.value)} />
        <p className="muted small">Bigger requests need a second person.</p>
      </div>
      <div className="field">
        <label htmlFor="ms-days">Reminder days after due date</label>
        <input id="ms-days" value={days} onChange={(e) => setDays(e.target.value)} />
        <p className="muted small">For example 1, 7, 14. Leave empty to send none.</p>
      </div>
      <div className="field">
        <label htmlFor="ms-ai">Value of 1 AI credit (cents)</label>
        <input id="ms-ai" inputMode="numeric" value={ai} onChange={(e) => setAi(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="ms-sms">Value of 1 SMS credit (cents)</label>
        <input id="ms-sms" inputMode="numeric" value={sms} onChange={(e) => setSms(e.target.value)} />
      </div>
      {['Subscriptions', 'Credits', 'One-off charges'].map((label, i) => (
        <div className="field" key={label}>
          <label htmlFor={`ms-code-${i}`}>Xero account code: {label}</label>
          <input id={`ms-code-${i}`} value={codes[i]} onChange={(e) => setCodes(codes.map((c, j) => (j === i ? e.target.value : c)))} />
        </div>
      ))}
      <div className="pricing-wide">
        <Notice error={error} message={message} />
      </div>
      <div className="row pricing-wide">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save money rules'}
        </button>
      </div>
    </form>
  );
  if (bare) return form;
  return (
    <section className="card" aria-labelledby="money-settings-heading">
      <h2 id="money-settings-heading">Money rules</h2>
      {form}
    </section>
  );
}

// ---------- Disputes ----------

function daysUntil(iso: string | null): number | null {
  if (!iso) return null;
  return Math.ceil((new Date(iso).getTime() - Date.now()) / 86_400_000);
}

export function DisputesView() {
  const [filter, setFilter] = useStoredState('disputes.filter', 'open');
  const [search, setSearch] = useStoredState('disputes.search', '');
  const [items, setItems] = useState<Dispute[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<{ items: Dispute[] }>('/api/billing/disputes')
      .then((d) => setItems(d.items))
      .catch((e) => setError(errorMessage(e)));
  }, []);

  const all = items ?? [];
  const openOnes = all.filter((d) => d.open);
  const soon = openOnes.filter((d) => {
    const left = daysUntil(d.evidenceDueUtc);
    return left != null && left <= 7;
  });
  const closed = all.filter((d) => !d.open);
  const won = closed.filter((d) => d.outcome === 'won');
  const byFilter: Record<string, Dispute[]> = { open: openOnes, soon, closed, '': all };
  const shown = (byFilter[filter] ?? all).filter((d) => includesText([d.practiceName, d.invoiceNumber, d.reason, d.statusLabel], search));

  const tiles: TileSpec[] = [
    { id: 'open', label: 'Open', value: items ? formatMoney(sumCents(openOnes, (d) => d.amountCents)) : '…', note: `${openOnes.length} dispute${openOnes.length === 1 ? '' : 's'}`, tone: 'bad' },
    { id: 'soon', label: 'Answer due within 7 days', value: items ? soon.length : '…', note: 'Send evidence in Stripe', tone: 'warn' },
    { id: 'closed', label: 'Closed', value: items ? closed.length : '…', note: `${won.length} won`, tone: 'ok' },
    { id: '', label: 'All disputes', value: items ? all.length : '…', note: 'Open and closed', tone: 'neutral' },
  ].map((t) => ({ ...t, pressed: filter === t.id, onClick: () => setFilter(t.id) }) as TileSpec);

  const filtered = search.trim() !== '';
  return (
    <div className="bm">
      <BmTiles label="Disputes" columns={4} tiles={tiles} />
      <section className="card bm-list" aria-labelledby="disputes-heading">
        <div className="bm-list-head">
          <BmHead
            id="disputes-heading"
            title="Disputes"
            sub="When a practice asks their bank to reverse a payment. Answer in Stripe before the evidence date. No reminders go out while a payment is disputed."
          />
        </div>
        <BmFilterBar active={filtered} onClear={() => setSearch('')} end={items && <span className="bm-count">{shown.length} shown</span>}>
          <SearchBox id="disputes-search" value={search} onChange={setSearch} label="Search disputes" placeholder="Practice, invoice or reason" />
        </BmFilterBar>
        <Notice error={error} message={null} />
        {items && shown.length === 0 ? (
          <EmptyState icon="check" title={filtered ? 'No disputes match' : filter === 'open' || filter === 'soon' ? 'No open disputes' : 'No disputes'}>
            <p>{filtered ? 'Try another search.' : 'Nothing to answer. Disputes show here as soon as Stripe tells the Back Office about one.'}</p>
          </EmptyState>
        ) : (
          <Table head={['Practice', 'Invoice', '#Amount', 'Reason', 'Status', 'Evidence due', '']} loading={!items} label="Disputes">
            {shown.map((d) => {
              const left = d.open ? daysUntil(d.evidenceDueUtc) : null;
              return (
                <tr key={d.id}>
                  <td data-label="Practice" className="bm-name">
                    {accountLink(d.accountId, d.practiceName)}
                    <span className="bm-sub">Opened {formatDay(d.createdUtc)}</span>
                  </td>
                  <td data-label="Invoice" className="bm-nowrap">
                    {d.invoiceNumber ?? '–'}
                  </td>
                  <td data-label="Amount" className="num">
                    {formatMoney(d.amountCents)}
                  </td>
                  <td data-label="Reason" className="bm-reason">
                    {d.reason.charAt(0).toUpperCase() + d.reason.slice(1).replace(/_/g, ' ')}
                  </td>
                  <td data-label="Status">
                    <span className={`badge ${d.open ? 'bad' : d.outcome === 'won' ? 'ok' : 'neutral'}`}>{d.statusLabel}</span>
                  </td>
                  <td data-label="Evidence due" className="bm-nowrap">
                    {d.open ? (
                      <>
                        {formatDay(d.evidenceDueUtc, 'Not given')}
                        {left != null && (
                          <span className="bm-sub">{left < 0 ? 'Past due' : left === 0 ? 'Due today' : `${left} day${left === 1 ? '' : 's'} left`}</span>
                        )}
                      </>
                    ) : (
                      '–'
                    )}
                  </td>
                  <td data-label="">
                    <a className="bm-nowrap" href={d.stripeUrl} target="_blank" rel="noreferrer">
                      Open in Stripe<span className="visually-hidden"> (opens in a new tab)</span>
                    </a>
                  </td>
                </tr>
              );
            })}
          </Table>
        )}
      </section>
    </div>
  );
}

// ---------- Export ----------

const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

function presets(): { id: string; label: string; from: string; to: string }[] {
  const t = new Date();
  const y = t.getFullYear();
  const m = t.getMonth();
  const q = Math.floor(m / 3) * 3;
  const fy = m >= 6 ? y : y - 1; // Australian financial year starts 1 July
  return [
    { id: 'last-month', label: 'Last month', from: iso(new Date(y, m - 1, 1)), to: iso(new Date(y, m, 0)) },
    { id: 'this-month', label: 'This month so far', from: iso(new Date(y, m, 1)), to: iso(t) },
    { id: 'last-quarter', label: 'Last quarter', from: iso(new Date(y, q - 3, 1)), to: iso(new Date(y, q, 0)) },
    { id: 'this-fy', label: 'This financial year', from: iso(new Date(fy, 6, 1)), to: iso(t) },
    { id: 'last-fy', label: 'Last financial year', from: iso(new Date(fy - 1, 6, 1)), to: iso(new Date(fy, 5, 30)) },
  ];
}

export function ExportView() {
  const choices = useMemo(presets, []);
  const [from, setFrom] = useState(choices[0].from);
  const [to, setTo] = useState(choices[0].to);
  const valid = from !== '' && to !== '' && from <= to;
  const preset = choices.find((p) => p.from === from && p.to === to)?.id ?? '';

  return (
    <div className="bm">
      <section className="card" aria-labelledby="export-heading">
        <BmHead
          id="export-heading"
          title="Accounting export"
          sub="Choose the dates, then download the CSV files you need for your accountant or Xero. Each download is recorded in the audit log."
        />
        <div className="bm-range" style={{ marginTop: '1rem' }}>
          <div className="field">
            <label htmlFor="export-from">From</label>
            <input id="export-from" type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="export-to">To</label>
            <input id="export-to" type="date" value={to} onChange={(e) => setTo(e.target.value)} />
          </div>
          <FilterChips
            label="Quick dates"
            value={preset}
            onChange={(id) => {
              const p = choices.find((c) => c.id === id);
              if (p) {
                setFrom(p.from);
                setTo(p.to);
              }
            }}
            options={choices.map((c) => ({ value: c.id, label: c.label }))}
          />
        </div>
        {valid ? (
          <p className="muted small" role="status">
            {formatDay(from)} to {formatDay(to)}
          </p>
        ) : (
          <p className="error small" role="alert">
            The end date must be on or after the start date.
          </p>
        )}
      </section>
      <div className="bm-export-grid">
        {exportKinds.map((k) => (
          <article key={k.id} className="bm-export-card" aria-labelledby={`export-${k.id}`}>
            <h3 id={`export-${k.id}`}>{k.label}</h3>
            <p>{k.help}</p>
            <div className="bm-export-go">
              {valid ? (
                <a className="button secondary small" href={`/api/billing/export/${k.id}.csv?from=${from}&to=${to}`} download>
                  Download CSV<span className="visually-hidden">: {k.label}</span>
                </a>
              ) : (
                <span className="muted small">Choose the dates first.</span>
              )}
            </div>
          </article>
        ))}
      </div>
    </div>
  );
}

// ---------- On a billing account ----------

type ActionKind = 'refund' | 'credit_note' | 'one_off_charge' | 'credit_adjustment';

const actionLabels: Record<ActionKind, string> = {
  refund: 'Refund',
  credit_note: 'Credit note',
  one_off_charge: 'One-off charge',
  credit_adjustment: 'Adjust credits',
};

/** Money on one practice: invoices with refund and credit, one-off charges, credits, requests and reminders. */
export function AccountMoneyCard({ me, accountId, practiceName }: { me: Me; accountId: string; practiceName: string }) {
  const [data, setData] = useState<AccountMoney | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [action, setAction] = useState<ActionKind | null>(null);
  const [invoiceId, setInvoiceId] = useState('');
  const canAsk = can(me, P.moneyEdit);
  const canRemind = can(me, P.outstandingEdit);

  async function load() {
    try {
      setData(await api<AccountMoney>(`/api/billing/accounts/${accountId}/money`));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    setData(null);
    void load();
  }, [accountId]);

  async function run(key: string, work: () => Promise<{ message: string }>) {
    setBusy(key);
    setError(null);
    setMessage(null);
    try {
      setMessage((await work()).message);
      await load();
    } catch (e) {
      setError(errorMessage(e));
      await load();
    } finally {
      setBusy(null);
    }
  }

  function start(kind: ActionKind, invoice?: BillingInvoice) {
    setAction(kind);
    setInvoiceId(invoice?.id ?? '');
    setMessage(null);
    setError(null);
  }

  if (!data) return <Notice error={error} message={null} />;
  const stripeInvoices = data.invoices.filter((i) => i.source === 'stripe');
  const waiting = data.requests.filter((r) => r.status === 'pending_approval').length;
  return (
    <section className="card bm bm-account" aria-labelledby="money-heading">
      <BmHead
        id="money-heading"
        title={
          <span className="bm-badges" style={{ gap: '0.5rem' }}>
            <span>Money</span>
            {data.outstandingCents > 0 && <span className="badge warn">{formatMoney(data.outstandingCents)} unpaid</span>}
            {data.openDisputes > 0 && (
              <span className="badge bad">
                {data.openDisputes} open dispute{data.openDisputes === 1 ? '' : 's'}
              </span>
            )}
            {waiting > 0 && <span className="badge warn">{waiting} waiting for approval</span>}
          </span>
        }
        sub={
          <>
            {data.lastRefreshedUtc ? `Stripe invoices last updated ${formatDate(data.lastRefreshedUtc)}.` : 'No Stripe invoices yet.'} Requests over{' '}
            {formatMoney(data.settings.approvalThresholdCents)} need a second person to approve.
          </>
        }
        actions={
          <>
            <button
              type="button"
              className="secondary small"
              disabled={busy !== null || !data.stripeConnected}
              title={data.stripeConnected ? undefined : 'Stripe isn’t connected on this server'}
              onClick={() => run('refresh', () => api<{ message: string }>(`/api/billing/accounts/${accountId}/refresh-invoices`, { method: 'POST' }))}
            >
              {busy === 'refresh' ? 'Refreshing…' : 'Refresh from Stripe'}
            </button>
            {canRemind && (
              <button
                type="button"
                className="secondary small"
                disabled={busy !== null}
                onClick={() => run('card', () => api<{ message: string }>(`/api/billing/accounts/${accountId}/ask-new-card`, { method: 'POST' }))}
              >
                {busy === 'card' ? 'Sending…' : 'Ask for new card details'}
              </button>
            )}
          </>
        }
      />
      <Notice error={error} message={message} />

      {canAsk && (
        <div className="bm-actions-bar" role="group" aria-label="Money actions">
          <span>New</span>
          {(Object.keys(actionLabels) as ActionKind[]).map((k) => (
            <button key={k} type="button" className={action === k ? 'primary small' : 'secondary small'} aria-pressed={action === k} onClick={() => start(k)}>
              {actionLabels[k]}
            </button>
          ))}
        </div>
      )}
      {action && (
        <MoneyActionForm
          kind={action}
          accountId={accountId}
          practiceName={practiceName}
          invoices={stripeInvoices}
          invoiceId={invoiceId}
          settings={data.settings}
          kavaniiConnected={data.kavaniiConnected}
          onClose={() => setAction(null)}
          onDone={(text) => {
            setAction(null);
            setMessage(text);
            void load();
          }}
        />
      )}

      <h3 className="bm-account-h">
        Invoices <span className="muted small">({data.invoices.length})</span>
      </h3>
      {data.invoices.length === 0 ? (
        <p className="muted small">No invoices yet. They show here once Stripe bills this practice.</p>
      ) : (
        <div className="bm-framed">
          <Table head={['Date', 'Invoice', '#Total', 'Status', '']} label="Invoices">
            {data.invoices.slice(0, 50).map((i) => (
              <tr key={i.id}>
                <td data-label="Date" className="bm-nowrap">
                  {formatDay(i.date)}
                </td>
                <td data-label="Invoice">
                  <span className="bm-nowrap">{invoiceLink(i.url, i.number ?? i.id)}</span>
                  <span className="bm-sub">
                    {i.kindLabel}
                    {i.source === 'zoho' ? ' · From Zoho' : ''}
                  </span>
                </td>
                <td data-label="Total" className="num">
                  {formatMoney(i.totalIncGst)}
                  {i.amountRemaining > 0 && <span className="bm-sub">{formatMoney(i.amountRemaining)} owed</span>}
                </td>
                <td data-label="Status">
                  <InvoiceStatus invoice={i} />
                </td>
                <td data-label="">
                  <div className="bm-row-actions">
                    {canAsk && i.source === 'stripe' && i.refundable > 0 && (
                      <button type="button" className="secondary small" onClick={() => start('refund', i)}>
                        Refund
                      </button>
                    )}
                    {canAsk && i.source === 'stripe' && (i.refundable > 0 || i.reducible > 0) && (
                      <button type="button" className="secondary small" onClick={() => start('credit_note', i)}>
                        Credit note
                      </button>
                    )}
                    {canRemind && i.source === 'stripe' && i.status === 'open' && !i.disputed && i.rowId != null && (
                      <button
                        type="button"
                        className="secondary small"
                        disabled={busy !== null}
                        onClick={() => run(`r${i.rowId}`, () => api<{ message: string }>(`/api/billing/outstanding/${i.rowId}/remind`, { method: 'POST' }))}
                      >
                        {busy === `r${i.rowId}` ? 'Sending…' : 'Send reminder'}
                      </button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
          </Table>
        </div>
      )}

      <h3 className="bm-account-h">Money requests</h3>
      {data.requests.length === 0 ? (
        <p className="muted small">No money requests for this practice.</p>
      ) : (
        <div className="bm-framed">
          <RequestList
            items={data.requests}
            onChanged={(text) => {
              if (text) setMessage(text);
              void load();
            }}
            onError={setError}
            empty="No money requests for this practice."
          />
        </div>
      )}

      {data.disputes.length > 0 && (
        <>
          <h3 className="bm-account-h">Disputes</h3>
          <ul className="bm-timeline">
            {data.disputes.map((d) => (
              <li key={d.id}>
                <strong className="bm-num">{formatMoney(d.amountCents)}</strong>
                <span className={`badge ${d.open ? 'bad' : 'neutral'}`}>{d.statusLabel}</span>
                <span className="muted small">
                  opened {formatDay(d.createdUtc)}
                  {d.open && d.evidenceDueUtc ? `, answer by ${formatDay(d.evidenceDueUtc)}` : ''}
                </span>
                <a href={d.stripeUrl} target="_blank" rel="noreferrer">
                  Open in Stripe
                </a>
              </li>
            ))}
          </ul>
        </>
      )}

      {data.reminders.length > 0 && (
        <>
          <h3 className="bm-account-h">Reminders sent</h3>
          <ul className="bm-timeline">
            {data.reminders.map((r) => (
              <li key={r.id}>
                <span className="bm-nowrap">{formatDate(r.sentUtc)}</span>
                <span>
                  {r.kind === 'new-card' ? 'Asked for new card details' : `Reminder${r.step ? ` (day ${r.step})` : ''}`}
                  {r.invoiceNumber ? ` for ${r.invoiceNumber}` : ''}
                </span>
                <span className="muted small">
                  {r.outcome === 'sent'
                    ? `to ${r.sentTo}`
                    : r.outcome === 'queued'
                      ? 'waiting to send (see Notices)'
                      : r.outcome === 'held'
                        ? 'held back (notices are off for this practice)'
                        : `not sent: ${r.error}`}{' '}
                  · {r.sentByName}
                </span>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

function MoneyActionForm({
  kind,
  accountId,
  practiceName,
  invoices,
  invoiceId: startInvoice,
  settings,
  kavaniiConnected,
  onClose,
  onDone,
}: {
  kind: ActionKind;
  accountId: string;
  practiceName: string;
  invoices: BillingInvoice[];
  invoiceId: string;
  settings: MoneySettings;
  kavaniiConnected: boolean;
  onClose: () => void;
  onDone: (message: string) => void;
}) {
  const [invoiceId, setInvoiceId] = useState(startInvoice);
  const [amount, setAmount] = useState('');
  const [mode, setMode] = useState('');
  const [description, setDescription] = useState('');
  const [chargeNow, setChargeNow] = useState(true);
  const [creditType, setCreditType] = useState<'ai' | 'sms'>('ai');
  const [credits, setCredits] = useState('');
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ask, confirmUi] = useInlineConfirm();

  useEffect(() => setInvoiceId(startInvoice), [startInvoice]);

  const invoice = invoices.find((i) => i.id === invoiceId);
  const candidates =
    kind === 'refund' ? invoices.filter((i) => i.refundable > 0) : invoices.filter((i) => i.refundable > 0 || i.reducible > 0);
  const limit = invoice ? (kind === 'credit_note' && invoice.status === 'open' ? invoice.reducible : invoice.refundable) : 0;
  const cents = parseDollars(amount);
  const creditCount = parseInt(credits, 10);

  // What the request is worth including GST, the same way the server works it out.
  const value =
    kind === 'one_off_charge'
      ? cents == null
        ? null
        : cents + Math.round(cents * 0.1)
      : kind === 'credit_adjustment'
        ? Number.isNaN(creditCount)
          ? null
          : Math.abs(creditCount) * (creditType === 'ai' ? settings.aiCreditCents : settings.smsCreditCents)
        : cents;
  const needsSecond = value != null && value > settings.approvalThresholdCents;

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    if (!reason.trim()) return setError('Give a reason. It’s kept with the request and in the audit log.');
    let body: Record<string, unknown> = { kind, reason: reason.trim() };
    let what: string;
    if (kind === 'refund' || kind === 'credit_note') {
      if (!invoice) return setError('Choose the invoice.');
      if (cents == null || cents < 1) return setError('Enter the amount in dollars, for example 50.');
      if (cents > limit) return setError(`You can ${kind === 'refund' ? 'refund' : 'credit'} up to ${formatMoney(limit)} on this invoice.`);
      const chosenMode = kind === 'credit_note' ? mode || (invoice.status === 'open' ? 'reduce' : 'credit') : undefined;
      body = { ...body, invoiceId: invoice.id, amountCents: cents, mode: chosenMode };
      what =
        kind === 'refund'
          ? `Refund ${formatMoney(cents)} on invoice ${invoice.number ?? invoice.id} to ${practiceName}?`
          : `Credit note of ${formatMoney(cents)} on invoice ${invoice.number ?? invoice.id} (${modeLabel(chosenMode!).toLowerCase()})?`;
    } else if (kind === 'one_off_charge') {
      if (cents == null || cents < 1) return setError('Enter the amount before GST, for example 150.');
      if (!description.trim()) return setError('Say what the charge is for. It’s shown on the invoice.');
      body = { ...body, amountCents: cents, description: description.trim(), chargeNow };
      what = `Charge ${practiceName} ${formatMoney(cents)} + GST (${formatMoney(value ?? 0)}) for “${description.trim()}”${chargeNow ? ' to their saved card or bank account now' : ' by emailed invoice'}?`;
    } else {
      if (Number.isNaN(creditCount) || creditCount === 0) return setError('Enter the credits to add, or a minus number to take away.');
      body = { ...body, creditType, credits: creditCount };
      what = `${creditCount > 0 ? 'Add' : 'Take away'} ${Math.abs(creditCount).toLocaleString('en-AU')} ${creditType === 'ai' ? 'AI' : 'SMS'} credits for ${practiceName}?`;
    }
    if (!(await ask(needsSecond ? `${what}\n\nThis is over the limit, so it waits for a second person to approve.` : what, { confirmLabel: needsSecond ? 'Ask for approval' : 'Go ahead' })))
      return;
    setBusy(true);
    try {
      const result = await api<MoneyResult>(`/api/billing/accounts/${accountId}/money-requests`, { method: 'POST', body });
      onDone(result.message);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="grid-form bm-cost-form" onSubmit={submit} aria-label={actionLabels[kind]}>
      <h4 className="pricing-wide">{actionLabels[kind]}</h4>
      {(kind === 'refund' || kind === 'credit_note') && (
        <>
          <div className="field pricing-wide">
            <label htmlFor="money-invoice">Invoice</label>
            <select id="money-invoice" value={invoiceId} onChange={(e) => setInvoiceId(e.target.value)} required>
              <option value="">Choose an invoice</option>
              {candidates.map((i) => (
                <option key={i.id} value={i.id}>
                  {i.number ?? i.id} · {formatDay(i.date)} · {formatMoney(i.totalIncGst)} · {invoiceStatusLabels[i.status] ?? i.status}
                </option>
              ))}
            </select>
            {candidates.length === 0 && <p className="muted small">No Stripe invoice here can be {kind === 'refund' ? 'refunded' : 'credited'}. Zoho invoices are handled outside the Back Office.</p>}
          </div>
          {kind === 'credit_note' && invoice?.status === 'paid' && (
            <div className="field">
              <label htmlFor="money-mode">What happens</label>
              <select id="money-mode" value={mode || 'credit'} onChange={(e) => setMode(e.target.value)}>
                <option value="credit">Credit for their next invoice</option>
                <option value="refund">Pay it back to them</option>
              </select>
            </div>
          )}
          <div className="field">
            <label htmlFor="money-amount">Amount ($, including GST)</label>
            <input id="money-amount" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} required />
            {invoice && <p className="muted small">Up to {formatMoney(limit)}.</p>}
          </div>
        </>
      )}
      {kind === 'one_off_charge' && (
        <>
          <div className="field">
            <label htmlFor="money-amount">Amount ($, before GST)</label>
            <input id="money-amount" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} required />
            {value != null && <p className="muted small">{formatMoney(value)} with GST.</p>}
          </div>
          <div className="field pricing-wide">
            <label htmlFor="money-description">What it’s for (shown on the invoice)</label>
            <input id="money-description" maxLength={200} value={description} onChange={(e) => setDescription(e.target.value)} required />
          </div>
          <div className="field pricing-wide">
            <label>
              <input type="checkbox" checked={chargeNow} onChange={(e) => setChargeNow(e.target.checked)} /> Charge their saved card or bank account now
            </label>
            <p className="muted small">Untick to email them an invoice to pay within 14 days.</p>
          </div>
        </>
      )}
      {kind === 'credit_adjustment' && (
        <>
          {!kavaniiConnected && <p className="error small pricing-wide">The Kavanii connection isn’t set up on this server, so credits can’t be changed.</p>}
          <div className="field">
            <label htmlFor="money-credit-type">Credits</label>
            <select id="money-credit-type" value={creditType} onChange={(e) => setCreditType(e.target.value as 'ai' | 'sms')}>
              <option value="ai">AI credits</option>
              <option value="sms">SMS credits</option>
            </select>
          </div>
          <div className="field">
            <label htmlFor="money-credits">How many</label>
            <input id="money-credits" inputMode="numeric" value={credits} onChange={(e) => setCredits(e.target.value)} required />
            <p className="muted small">Use a minus number to take credits away. Worth {formatMoney(value ?? 0)}.</p>
          </div>
        </>
      )}
      <div className="field pricing-wide">
        <label htmlFor="money-reason">Reason</label>
        <textarea id="money-reason" rows={2} maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} required />
      </div>
      {needsSecond && (
        <p className="notice pricing-wide">
          Needs a second person to approve. It’s over the {formatMoney(settings.approvalThresholdCents)} limit, so it waits until someone else approves it.
        </p>
      )}
      {error && (
        <p className="error pricing-wide" role="alert">
          {error}
        </p>
      )}
      <div className="row pricing-wide">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Sending…' : needsSecond ? 'Ask for approval' : actionLabels[kind]}
        </button>
        <button type="button" className="secondary" onClick={onClose}>
          Close
        </button>
      </div>
      {confirmUi && <div className="pricing-wide">{confirmUi}</div>}
    </form>
  );
}
