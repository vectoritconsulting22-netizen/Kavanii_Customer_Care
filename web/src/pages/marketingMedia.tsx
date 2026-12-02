// Media library: upload (drop zone), thumbnails, alt text, where used, default campaign image, AI graphics.
import { useRef, useState, type DragEvent } from 'react';
import { errorMessage } from '../api';
import { FilterChips, useInlineConfirm } from './coreUi';
import { EmptyState, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import {
  allowedImageTypes,
  deleteMedia,
  generateMedia,
  getMedia,
  getMediaDetail,
  getStudioSettings,
  maxUploadBytes,
  resetDefaultImage,
  setDefaultImage,
  studioChannelLabels,
  updateMediaAlt,
  uploadMedia,
  type MediaImage,
  type MediaUsage,
} from './marketingStudioApi';
import './studio.css';

const sourceLabels: Record<MediaImage['source'], string> = { upload: 'Uploaded', ai: 'AI', default: 'Built-in' };

function size(bytes: number): string {
  return bytes >= 1024 * 1024
    ? `${(bytes / 1024 / 1024).toFixed(1)} MB`
    : `${Math.max(1, Math.round(bytes / 1024))} KB`;
}

/** Quick checks before upload; the server checks the bytes again and has the final say. */
function precheck(file: File): string | null {
  if (file.size > maxUploadBytes) return `“${file.name}” is over 5 MB. Make it smaller and try again.`;
  if (file.type === 'image/svg+xml' || file.name.toLowerCase().endsWith('.svg'))
    return 'SVG files aren’t accepted because they can contain scripts. Save it as PNG, JPEG, GIF or WebP.';
  if (file.type && !allowedImageTypes.includes(file.type))
    return `“${file.name}” isn’t a PNG, JPEG, GIF or WebP image.`;
  return null;
}

/** A drop zone plus alt text. Calls onUploaded with the stored image (or the existing copy of an identical file). */
export function UploadBox({
  onUploaded,
  compact,
}: {
  onUploaded: (image: MediaImage, note: string | null) => void;
  compact?: boolean;
}) {
  const [file, setFile] = useState<File | null>(null);
  const [alt, setAlt] = useState('');
  const [over, setOver] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const input = useRef<HTMLInputElement>(null);

  function choose(f: File | undefined) {
    if (!f) return;
    const problem = precheck(f);
    setError(problem);
    setFile(problem ? null : f);
  }

  function drop(e: DragEvent) {
    e.preventDefault();
    setOver(false);
    choose(e.dataTransfer.files[0]);
  }

  async function upload() {
    if (!file) return;
    if (!alt.trim()) {
      setError('Add alt text: a short description of the image for people using screen readers.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const r = await uploadMedia(file, alt.trim());
      onUploaded(r.image, r.message);
      setFile(null);
      setAlt('');
      if (input.current) input.current.value = '';
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className={`st-upload${compact ? ' compact' : ''}`}>
      <div
        className={`st-drop${over ? ' over' : ''}`}
        onDragOver={(e) => {
          e.preventDefault();
          setOver(true);
        }}
        onDragLeave={() => setOver(false)}
        onDrop={drop}
      >
        <Icon name="inbox" size={22} />
        <p>
          <strong>Drop an image here</strong> or{' '}
          <label className="st-file-label">
            choose a file
            <input
              ref={input}
              type="file"
              accept=".png,.jpg,.jpeg,.gif,.webp,image/png,image/jpeg,image/gif,image/webp"
              className="visually-hidden"
              onChange={(e) => choose(e.target.files?.[0])}
            />
          </label>
        </p>
        <p className="muted small">PNG, JPEG, GIF or WebP, up to 5 MB. No SVG.</p>
        {file && (
          <p className="small">
            Ready: <strong>{file.name}</strong> ({size(file.size)})
          </p>
        )}
      </div>
      {file && (
        <div className="st-upload-alt">
          <div className="field">
            <label htmlFor="st-upload-alt">Alt text (required)</label>
            <input
              id="st-upload-alt"
              maxLength={300}
              value={alt}
              placeholder="For example: A practice manager checking the day's bookings"
              onChange={(e) => setAlt(e.target.value)}
            />
          </div>
          <button type="button" className="primary" disabled={busy} onClick={() => void upload()}>
            {busy ? 'Uploading…' : 'Upload'}
          </button>
        </div>
      )}
      <ErrorText error={error} />
    </div>
  );
}

/** Pick an image from the library (or upload one). */
export function MediaPicker({
  value,
  onChange,
}: {
  value: string | null;
  onChange: (image: MediaImage | null) => void;
}) {
  const list = useLoad(() => getMedia().then((r) => r.items), []);
  const [note, setNote] = useState<string | null>(null);
  return (
    <div className="st-picker">
      <UploadBox
        compact
        onUploaded={(image, message) => {
          setNote(message);
          list.reload();
          onChange(image);
        }}
      />
      {note && <p className="notice small">{note}</p>}
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={2} variant="cards" label="Loading images…" />}
      {list.data && list.data.length > 0 && (
        <div className="st-thumbs" role="radiogroup" aria-label="Choose an image">
          {list.data.map((img) => (
            <button
              key={img.id}
              type="button"
              role="radio"
              aria-checked={value === img.id}
              className="st-thumb"
              onClick={() => onChange(value === img.id ? null : img)}
              title={img.altText}
            >
              <img src={img.url} alt={img.altText} loading="lazy" />
              {img.isDefault && <span className="badge info st-thumb-tag">Default</span>}
              {img.isSample && <span className="badge warn st-thumb-tag">Sample</span>}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}

export function MediaTab({ manage }: { manage: boolean }) {
  const [source, setSource] = useState('');
  const list = useLoad(() => getMedia().then((r) => r.items), []);
  const settings = useLoad(getStudioSettings, []);
  const [selected, setSelected] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [prompt, setPrompt] = useState('');
  const [promptAlt, setPromptAlt] = useState('');
  const [generating, setGenerating] = useState(false);
  const [genError, setGenError] = useState<string | null>(null);

  const shown = (list.data ?? []).filter((i) => !source || i.source === source);
  const gen = settings.data?.imageGenerator;

  async function generate() {
    setGenerating(true);
    setGenError(null);
    try {
      const r = await generateMedia(prompt.trim(), promptAlt.trim() || undefined);
      setMessage(
        r.image.isSample ? 'Sample image made (demo mode, not AI artwork).' : 'AI image made and added to the library.',
      );
      setPrompt('');
      setPromptAlt('');
      list.reload();
      setSelected(r.image.id);
    } catch (e) {
      setGenError(errorMessage(e));
    } finally {
      setGenerating(false);
    }
  }

  return (
    <section aria-labelledby="mkt-media">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-media">Media library</h2>
          <p>
            Images for campaign content. Every image needs alt text; identical files are stored once. Images that are
            the default or in use can’t be deleted.
          </p>
        </div>
      </div>
      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}
      {manage && (
        <div className="st-media-tools">
          <div className="card">
            <h3 className="st-card-title">Upload an image</h3>
            <UploadBox
              onUploaded={(image, note) => {
                setMessage(note ?? `“${image.fileName}” added to the library.`);
                list.reload();
                setSelected(image.id);
              }}
            />
          </div>
          <div className="card">
            <h3 className="st-card-title">
              <Icon name="sparkles" size={16} /> Make a graphic with AI
            </h3>
            {gen && !gen.configured && (
              <p className="notice warn small">
                {gen.message}
                {gen.missingSettings.length > 0 && (
                  <>
                    {' '}
                    Setting: <code>{gen.missingSettings.join(', ')}</code>
                  </>
                )}
              </p>
            )}
            {gen?.sample && <p className="notice small">{gen.message}</p>}
            <div className="field">
              <label htmlFor="st-gen-prompt">Describe the graphic</label>
              <textarea
                id="st-gen-prompt"
                rows={3}
                maxLength={1000}
                value={prompt}
                disabled={!gen?.configured}
                placeholder="A calm, modern clinic reception with a tablet showing a booking calendar"
                onChange={(e) => setPrompt(e.target.value)}
              />
            </div>
            <div className="field">
              <label htmlFor="st-gen-alt">Alt text (optional: we’ll describe it from your prompt)</label>
              <input
                id="st-gen-alt"
                maxLength={300}
                value={promptAlt}
                disabled={!gen?.configured}
                onChange={(e) => setPromptAlt(e.target.value)}
              />
            </div>
            <button
              type="button"
              className="secondary"
              disabled={!gen?.configured || !prompt.trim() || generating}
              onClick={() => void generate()}
            >
              {generating ? 'Making…' : 'Make graphic'}
            </button>
            <ErrorText error={genError} />
          </div>
        </div>
      )}
      <div className="gx-toolbar">
        <FilterChips
          label="Show images"
          value={source}
          onChange={setSource}
          options={[
            { value: '', label: 'All', count: list.data?.length ?? null },
            { value: 'upload', label: 'Uploaded' },
            { value: 'ai', label: 'AI' },
            { value: 'default', label: 'Built-in' },
          ]}
        />
      </div>
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={6} variant="cards" label="Loading images…" />}
      {list.data && shown.length === 0 && (
        <EmptyState
          icon="inbox"
          title={source ? 'No images of this kind' : 'No images yet'}
          text={
            manage
              ? 'Upload a PNG, JPEG, GIF or WebP above to use it in your campaigns.'
              : 'Marketing hasn’t added any images yet.'
          }
        />
      )}
      {shown.length > 0 && (
        <div className="st-media-grid">
          {shown.map((img) => (
            <button
              key={img.id}
              type="button"
              className="st-media-card"
              aria-pressed={selected === img.id}
              onClick={() => setSelected(selected === img.id ? null : img.id)}
            >
              <span className="st-media-img">
                <img src={img.url} alt={img.altText} loading="lazy" />
              </span>
              <span className="st-media-meta">
                <span className="st-media-name">{img.fileName}</span>
                <span className="muted small">
                  {img.width && img.height ? `${img.width}×${img.height} · ` : ''}
                  {size(img.sizeBytes)} · {sourceLabels[img.source]}
                </span>
                <span className="st-badges">
                  {img.isDefault && <span className="badge info">Default</span>}
                  {img.isSample && <span className="badge warn">Sample</span>}
                  {img.usedBy > 0 ? (
                    <span className="badge neutral">Used in {img.usedBy}</span>
                  ) : (
                    <span className="badge neutral">Not used</span>
                  )}
                </span>
              </span>
            </button>
          ))}
        </div>
      )}
      {selected && (
        <MediaDetailPanel
          key={selected}
          id={selected}
          manage={manage}
          onChanged={(msg) => {
            setMessage(msg);
            list.reload();
          }}
          onDeleted={(msg) => {
            setMessage(msg);
            setSelected(null);
            list.reload();
          }}
        />
      )}
    </section>
  );
}

function MediaDetailPanel({
  id,
  manage,
  onChanged,
  onDeleted,
}: {
  id: string;
  manage: boolean;
  onChanged: (message: string) => void;
  onDeleted: (message: string) => void;
}) {
  const detail = useLoad(() => getMediaDetail(id), [id]);
  const [alt, setAlt] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();
  const img = detail.data?.image;

  async function run(action: () => Promise<unknown>, message: string) {
    setError(null);
    try {
      await action();
      detail.reload();
      onChanged(message);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  async function remove() {
    if (!img) return;
    const ok = await ask(`Delete “${img.fileName}”?\n\nIt will be removed from the library. This can’t be undone.`, {
      confirmLabel: 'Delete image',
      danger: true,
    });
    if (!ok) return;
    setError(null);
    try {
      await deleteMedia(img.id);
      onDeleted(`“${img.fileName}” was deleted.`);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <section className="card st-media-detail" aria-label="Image details">
      <ErrorText error={detail.error} />
      {!img && !detail.error && <Skeleton rows={3} label="Loading image…" />}
      {img && (
        <div className="st-media-detail-grid">
          <img src={img.url} alt={img.altText} className="st-media-large" />
          <div>
            <h3 className="st-card-title">{img.fileName}</h3>
            <p className="muted small">
              {img.contentType} · {img.width && img.height ? `${img.width}×${img.height} · ` : ''}
              {size(img.sizeBytes)} · {sourceLabels[img.source]}
              {img.isSample && ' (sample, not AI)'} · added by {img.createdBy}
            </p>
            {img.prompt && <p className="small">Prompt: {img.prompt}</p>}
            <div className="field">
              <label htmlFor="st-alt-edit">Alt text</label>
              <input
                id="st-alt-edit"
                maxLength={300}
                value={alt ?? img.altText}
                disabled={!manage}
                onChange={(e) => setAlt(e.target.value)}
              />
            </div>
            {manage && (
              <div className="row">
                <button
                  type="button"
                  className="secondary"
                  disabled={alt === null || alt.trim() === img.altText}
                  onClick={() => void run(() => updateMediaAlt(img.id, (alt ?? '').trim()), 'Alt text saved.')}
                >
                  Save alt text
                </button>
                {!img.isDefault && (
                  <button
                    type="button"
                    className="secondary"
                    onClick={() => void run(() => setDefaultImage(img.id), 'Default campaign image changed.')}
                  >
                    Make default
                  </button>
                )}
                {img.isDefault && !img.isBuiltIn && (
                  <button
                    type="button"
                    className="secondary"
                    onClick={() => void run(resetDefaultImage, 'Default reset to the built-in placeholder.')}
                  >
                    Reset default to built-in
                  </button>
                )}
                <button type="button" className="danger" onClick={() => void remove()}>
                  Delete
                </button>
              </div>
            )}
            {confirmUi}
            <ErrorText error={error} />
            <h4 className="st-subhead">Where it’s used</h4>
            <UsageList usage={detail.data!.usage} isDefault={img.isDefault} />
          </div>
        </div>
      )}
    </section>
  );
}

function UsageList({ usage, isDefault }: { usage: MediaUsage[]; isDefault: boolean }) {
  if (usage.length === 0 && !isDefault) return <p className="muted small">Not used anywhere yet. You can delete it.</p>;
  return (
    <ul className="st-usage">
      {isDefault && <li>The default campaign image (used when no graphic is chosen)</li>}
      {usage.map((u) => (
        <li key={`${u.kind}-${u.id}`}>
          <a href={u.kind === 'content' ? `#/marketing/board/${u.id}` : `#/marketing/programs/${u.programId}`}>
            {u.kind === 'content' && u.channel ? `${studioChannelLabels[u.channel]} content` : 'Campaign graphic'}
          </a>{' '}
          in {u.programName}
          {u.status && <span className="muted small"> ({u.status})</span>}
        </li>
      ))}
    </ul>
  );
}
