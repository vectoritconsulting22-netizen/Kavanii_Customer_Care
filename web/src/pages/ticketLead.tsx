// Convert to lead: a ticket that is really a sales enquiry (a Calendly booking, someone asking about Kavanii) becomes a
// lead in Growth, and the ticket closes without anything being sent to the sender. The details are filled in from the
// ticket (read from the Calendly email when it is one) for the agent to check first.
import { useEffect, useState, type FormEvent } from 'react';
import { api, errorMessage } from '../api';
import type { DeskDetail } from './supportApi';

interface LeadDraft {
  source: string;
  practiceName: string | null;
  contactName: string | null;
  contactEmail: string | null;
  contactPhone: string | null;
  notes: string | null;
  demoAtUtc: string | null;
  fromCalendly: boolean;
  existingLeadId: string | null;
  existingLeadName: string | null;
  alreadyCustomer: boolean;
}

export interface LeadConversion {
  leadId: string;
  leadName: string;
  merged: boolean;
  ticket: DeskDetail;
}

/** "2026-12-17T10:30" in the browser's time, for a datetime-local input. */
function toLocalInput(utc: string | null): string {
  if (!utc) return '';
  const d = new Date(utc);
  if (Number.isNaN(d.getTime())) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

export function ConvertToLeadPanel({
  ticketId,
  onDone,
  onCancel,
}: {
  ticketId: string;
  onDone: (result: LeadConversion) => void;
  onCancel: () => void;
}) {
  const [draft, setDraft] = useState<LeadDraft | null>(null);
  const [practice, setPractice] = useState('');
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [phone, setPhone] = useState('');
  const [demo, setDemo] = useState('');
  const [notes, setNotes] = useState('');
  const [close, setClose] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let live = true;
    setDraft(null);
    setError(null);
    api<LeadDraft>(`/api/support/tickets/${ticketId}/lead-draft`)
      .then((d) => {
        if (!live) return;
        setDraft(d);
        setPractice(d.practiceName ?? '');
        setName(d.contactName ?? '');
        setEmail(d.contactEmail ?? '');
        setPhone(d.contactPhone ?? '');
        setDemo(toLocalInput(d.demoAtUtc));
        setNotes(d.notes ?? '');
      })
      .catch((e) => live && setError(errorMessage(e)));
    return () => {
      live = false;
    };
  }, [ticketId]);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const result = await api<LeadConversion>(`/api/support/tickets/${ticketId}/convert-to-lead`, {
        method: 'POST',
        body: {
          practiceName: practice,
          contactName: name,
          contactEmail: email,
          contactPhone: phone,
          notes,
          demoAtUtc: demo ? new Date(demo).toISOString() : null,
          closeTicket: close,
        },
      });
      onDone(result);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="lead-convert dk-inline-panel" onSubmit={submit} aria-label="Convert to lead">
      <h3 className="lead-convert-title">Convert to lead</h3>
      {!draft && !error && <p className="muted small">Reading the ticket…</p>}
      {draft && (
        <>
          {draft.fromCalendly && (
            <p className="muted small">Filled in from the Calendly booking: the person who booked is the contact.</p>
          )}
          {draft.alreadyCustomer && (
            <p className="notice small">This looks like an existing customer, so it may not be allowed as a lead.</p>
          )}
          {draft.existingLeadId && (
            <p className="muted small">
              A lead with this email or phone already exists ({draft.existingLeadName}); the ticket will be added to it.
            </p>
          )}
          <div className="priority-form">
            <label htmlFor="lc-practice">Practice name</label>
            <input id="lc-practice" required maxLength={300} value={practice} disabled={busy} onChange={(e) => setPractice(e.target.value)} />
            <label htmlFor="lc-name">Contact name</label>
            <input id="lc-name" maxLength={200} value={name} disabled={busy} onChange={(e) => setName(e.target.value)} />
            <label htmlFor="lc-email">Email</label>
            <input id="lc-email" type="email" maxLength={254} value={email} disabled={busy} onChange={(e) => setEmail(e.target.value)} />
            <label htmlFor="lc-phone">Phone</label>
            <input id="lc-phone" type="tel" maxLength={40} value={phone} disabled={busy} onChange={(e) => setPhone(e.target.value)} />
            <label htmlFor="lc-demo">Demo booked for</label>
            <input id="lc-demo" type="datetime-local" value={demo} disabled={busy} onChange={(e) => setDemo(e.target.value)} />
            <label htmlFor="lc-notes">Notes</label>
            <textarea id="lc-notes" rows={4} maxLength={4000} value={notes} disabled={busy} onChange={(e) => setNotes(e.target.value)} />
            <div className="row">
              <label className="checkbox">
                <input type="checkbox" checked={close} disabled={busy} onChange={(e) => setClose(e.target.checked)} /> Close the ticket
                (nothing is sent to the sender)
              </label>
            </div>
            <div className="row">
              <button type="submit" className="primary small-button" disabled={busy}>
                {draft.existingLeadId ? 'Add to lead' : 'Create lead'}
              </button>
              <button type="button" className="secondary small-button" disabled={busy} onClick={onCancel}>
                Cancel
              </button>
              <span className="muted small"> Leave the demo time empty if no demo is booked.</span>
            </div>
          </div>
        </>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </form>
  );
}
