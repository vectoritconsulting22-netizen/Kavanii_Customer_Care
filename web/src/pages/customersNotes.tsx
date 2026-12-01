// Customer 360, Notes tab: staff notes. Added, never edited or deleted.
import { useEffect, useState, type FormEvent } from 'react';
import { api, errorMessage, formatDate, type Me } from '../api';
import { maxNoteLength, type Note } from './customersApi';

export function NotesTab({ me, customerId, onChanged }: { me: Me; customerId: string; onChanged: () => void }) {
  const [notes, setNotes] = useState<Note[] | null>(null);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  useEffect(() => {
    setLoadError(null);
    api<{ items: Note[] }>(`/api/customers/${customerId}/notes`)
      .then((r) => setNotes(r.items))
      .catch((e) => setLoadError(errorMessage(e)));
  }, [customerId]);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!text.trim()) return;
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const note = await api<Note>(`/api/customers/${customerId}/notes`, { method: 'POST', body: { text } });
      setNotes((n) => [note, ...(n ?? [])]);
      setText('');
      setMessage('Note added.');
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="notes-heading">
      <h2 id="notes-heading">Notes</h2>
      <form onSubmit={submit} className="customers-note-form">
        <div className="field">
          <label htmlFor="customer-note">Add a note as {me.name}</label>
          <textarea
            id="customer-note"
            rows={4}
            maxLength={maxNoteLength}
            aria-describedby="customer-note-hint"
            value={text}
            onChange={(e) => setText(e.target.value)}
          />
          <p id="customer-note-hint" className="muted small">
            About the business only. Never include patient names or patient details. Notes can't be edited or deleted
            once added. {text.length > maxNoteLength - 500 && `${maxNoteLength - text.length} characters left.`}
          </p>
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div role="status">{message && <p className="notice">{message}</p>}</div>
        <button type="submit" disabled={busy || !text.trim()}>
          {busy ? 'Adding…' : 'Add note'}
        </button>
      </form>
      {loadError && (
        <p className="error" role="alert">
          {loadError}
        </p>
      )}
      {!notes && !loadError && <p>Loading notes…</p>}
      {notes && notes.length === 0 && <p>No notes yet.</p>}
      {notes && notes.length > 0 && (
        <ol className="customers-notes">
          {notes.map((n) => (
            <li key={n.id}>
              <p className="customers-pre">{n.text}</p>
              <p className="muted small">
                {n.staffName} · {formatDate(n.createdUtc)}
              </p>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}
