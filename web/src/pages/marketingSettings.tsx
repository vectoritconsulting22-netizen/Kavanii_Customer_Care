// Settings (Admin → Settings): every connection Growth needs (OpenAI, website/GitHub, Twilio, email, Google, Google Ads, sender
// details) in one place. Values are saved encrypted on the server; secrets are never sent back, only whether they're set.
import { useState, type FormEvent } from 'react';
import { errorMessage } from '../api';
import {
  getGrowthSettings,
  saveGrowthSettings,
  testGrowthSettings,
  type GrowthSettingField,
  type GrowthSettingGroup,
} from './marketingApi';
import { ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import './marketingSettings.css';

const sourceLabels: Record<GrowthSettingField['source'], string> = {
  app: 'Saved here',
  server: 'From the server',
  none: 'Not set',
};

const sourceTone: Record<GrowthSettingField['source'], string> = { app: 'ok', server: 'info', none: 'neutral' };

export function GrowthSettingsTab() {
  const { data, setData, error } = useLoad(getGrowthSettings, []);
  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={6} label="Loading settings…" />;
  return (
    <section aria-labelledby="gs-title" className="gs">
      <h2 id="gs-title" className="visually-hidden">
        Connections
      </h2>
      <p className="muted">
        Values saved here are encrypted and override the server’s own settings. Keys and passwords are never shown
        again: type a new one to replace it.
      </p>
      {!data.canEdit && (
        <p className="notice small">Only Admins and Platform Owners can change these. You can see what’s connected.</p>
      )}
      <nav className="gs-index" aria-label="Settings groups">
        {data.groups.map((g) => (
          <a key={g.id} href={`#gs-${g.id}`} onClick={(e) => jump(e, g.id)}>
            <span className={`gs-dot ${g.connected ? 'ok' : ''}`} aria-hidden="true" />
            {g.title}
          </a>
        ))}
      </nav>
      {data.groups.map((g) => (
        <GroupCard key={g.id} group={g} canEdit={data.canEdit} onSaved={setData} />
      ))}
    </section>
  );
}

/** In-page links without changing the #/marketing/... route. */
function jump(e: React.MouseEvent, id: string) {
  e.preventDefault();
  document.getElementById(`gs-${id}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
}

function GroupCard({
  group,
  canEdit,
  onSaved,
}: {
  group: GrowthSettingGroup;
  canEdit: boolean;
  onSaved: (s: Awaited<ReturnType<typeof getGrowthSettings>>) => void;
}) {
  // Only what the person changed is sent; '' removes a value saved here.
  const [changes, setChanges] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [test, setTest] = useState<{ ok: boolean; message: string } | null>(null);
  const changed = Object.keys(changes).length > 0;

  const valueOf = (f: GrowthSettingField) => (f.key in changes ? changes[f.key] : f.secret ? '' : (f.value ?? ''));
  const change = (f: GrowthSettingField, v: string) => {
    const next = { ...changes };
    // Back to what's there (or an empty secret box, which means "keep it"): nothing to send.
    if (v === (f.secret ? '' : (f.value ?? ''))) delete next[f.key];
    else next[f.key] = v;
    setChanges(next);
  };

  async function save(values: Record<string, string>, done: string) {
    setBusy(true);
    setError(null);
    setMessage(null);
    setTest(null);
    try {
      onSaved(await saveGrowthSettings(values));
      setChanges({});
      setMessage(done);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (changed) await save(changes, 'Saved. It applies straight away.');
  }

  async function runTest() {
    setBusy(true);
    setTest(null);
    setError(null);
    try {
      setTest(await testGrowthSettings(group.id));
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form id={`gs-${group.id}`} className="card gs-group" onSubmit={submit} aria-labelledby={`gs-${group.id}-title`}>
      <div className="gs-group-head">
        <div>
          <h3 id={`gs-${group.id}-title`} className="st-card-title">
            {group.title}
          </h3>
          <p className="muted small">{group.purpose}</p>
        </div>
        <span className={`badge ${group.connected ? 'ok' : 'warn'}`}>{group.connected ? 'Connected' : 'Not connected'}</span>
      </div>
      <p className={`notice small ${group.connected ? 'ok' : ''}`}>{group.status}</p>
      {group.note && <p className="muted small">{group.note}</p>}

      <div className="gs-fields">
        {group.fields.map((f) => (
          <SettingInput
            key={f.key}
            field={f}
            value={valueOf(f)}
            disabled={!canEdit || busy}
            removing={changes[f.key] === '' && f.source === 'app'}
            onChange={(v) => change(f, v)}
            onRemove={() => setChanges({ ...changes, [f.key]: '' })}
          />
        ))}
      </div>

      <ErrorText error={error} />
      {message && (
        <p className="notice ok small" role="status">
          {message}
        </p>
      )}
      {test && (
        <p className={`notice small ${test.ok ? 'ok' : 'warn'}`} role="status">
          {test.message}
        </p>
      )}
      {canEdit && (
        <div className="row">
          <button type="submit" className="primary" disabled={busy || !changed}>
            {busy ? 'Saving…' : 'Save'}
          </button>
          {changed && (
            <button type="button" className="secondary" disabled={busy} onClick={() => setChanges({})}>
              Undo changes
            </button>
          )}
          {group.testable && (
            <button type="button" className="secondary" disabled={busy || changed} onClick={() => void runTest()}>
              <Icon name="check" size={16} /> Test connection
            </button>
          )}
        </div>
      )}
    </form>
  );
}

function SettingInput({
  field: f,
  value,
  disabled,
  removing,
  onChange,
  onRemove,
}: {
  field: GrowthSettingField;
  value: string;
  disabled: boolean;
  removing: boolean;
  onChange: (v: string) => void;
  onRemove: () => void;
}) {
  const id = `gs-${f.key.replace(/[^A-Za-z0-9]/g, '-')}`;
  const helpId = `${id}-help`;
  const secretPlaceholder =
    f.source === 'none' ? (f.placeholder ?? '') : 'Saved. Type a new value to replace it.';
  let input;
  if (f.kind === 'bool')
    input = (
      <label className="gs-check">
        <input
          id={id}
          type="checkbox"
          checked={value === 'true'}
          disabled={disabled}
          onChange={(e) => onChange(e.target.checked ? 'true' : 'false')}
          aria-describedby={helpId}
        />
        <span>On</span>
      </label>
    );
  else if (f.kind === 'select')
    input = (
      <select id={id} value={value} disabled={disabled} onChange={(e) => onChange(e.target.value)} aria-describedby={helpId}>
        <option value="">Default</option>
        {f.options?.map((o) => (
          <option key={o} value={o}>
            {o}
          </option>
        ))}
      </select>
    );
  else if (f.kind === 'multiline-secret')
    input = (
      <textarea
        id={id}
        rows={4}
        value={value}
        disabled={disabled}
        autoComplete="off"
        spellCheck={false}
        placeholder={secretPlaceholder}
        onChange={(e) => onChange(e.target.value)}
        aria-describedby={helpId}
      />
    );
  else
    input = (
      <input
        id={id}
        type={f.kind === 'secret' ? 'password' : f.kind === 'number' ? 'number' : f.kind === 'url' ? 'url' : f.kind === 'email' ? 'email' : 'text'}
        value={value}
        disabled={disabled}
        autoComplete={f.secret ? 'new-password' : 'off'}
        spellCheck={false}
        placeholder={f.secret ? secretPlaceholder : (f.placeholder ?? '')}
        onChange={(e) => onChange(e.target.value)}
        aria-describedby={helpId}
      />
    );

  return (
    <div className={`field gs-field${f.kind === 'multiline-secret' ? ' span2' : ''}`}>
      <div className="gs-label-row">
        <label htmlFor={id}>{f.label}</label>
        <span className={`badge ${removing ? 'warn' : sourceTone[f.source]}`}>
          {removing ? 'Will be removed' : sourceLabels[f.source]}
        </span>
      </div>
      {input}
      <span id={helpId} className="muted small gs-help">
        {f.help}
        {f.help && ' '}
        <code>{f.key}</code>
        {f.source === 'app' && !disabled && !removing && (
          <>
            {' '}
            <button type="button" className="link-button" onClick={onRemove}>
              Remove saved value
            </button>
          </>
        )}
      </span>
    </div>
  );
}
