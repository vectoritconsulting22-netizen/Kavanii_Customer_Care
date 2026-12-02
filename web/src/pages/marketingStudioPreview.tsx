// Live previews: the same content shown as a LinkedIn, Facebook or Instagram post, an email, a search ad, a landing
// page or an SEO search result. Approximate looks only, so people can judge length and tone before approval.
import { useState } from 'react';
import { type ItemFields, type Serp, type StudioChannel } from './marketingStudioApi';

export const previewKinds = [
  { id: 'linkedin', label: 'LinkedIn' },
  { id: 'facebook', label: 'Facebook' },
  { id: 'instagram', label: 'Instagram' },
  { id: 'email', label: 'Email' },
  { id: 'ad', label: 'Search ad' },
  { id: 'landing', label: 'Landing page' },
  { id: 'seo', label: 'SEO result' },
] as const;
export type PreviewKind = (typeof previewKinds)[number]['id'];

export function previewFor(channel: StudioChannel): PreviewKind {
  switch (channel) {
    case 'linkedin':
    case 'facebook':
    case 'instagram':
    case 'email':
      return channel;
    case 'ads':
      return 'ad';
    case 'landing-page':
      return 'landing';
    case 'seo-article':
      return 'seo';
    case 'sms':
      return 'email';
  }
}

function host(url: string | null): string {
  if (!url) return 'kavanii.com.au';
  try {
    return new URL(url).host;
  } catch {
    return 'kavanii.com.au';
  }
}

function cut(text: string | null | undefined, max: number): string {
  const t = (text ?? '').trim();
  return t.length > max ? `${t.slice(0, max - 1)}…` : t;
}

function Paragraphs({ text, max }: { text: string | null | undefined; max?: number }) {
  const t = max ? cut(text, max) : (text ?? '');
  if (!t.trim()) return <p className="st-pv-empty">Your text will appear here.</p>;
  return (
    <>
      {t.split(/\n{2,}/).map((p, i) => (
        <p key={i}>{p.replace(/^#+\s*/, '')}</p>
      ))}
    </>
  );
}

function Picture({ url, alt, square }: { url: string | null; alt: string | null; square?: boolean }) {
  return url ? (
    <img className={`st-pv-img${square ? ' square' : ''}`} src={url} alt={alt ?? ''} />
  ) : (
    <div className={`st-pv-img placeholder${square ? ' square' : ''}`} aria-hidden="true">
      No image
    </div>
  );
}

export function LivePreview({
  fields,
  channel,
  imageUrl,
  imageAlt,
  link,
  serp,
  sender = 'Kavanii',
}: {
  fields: ItemFields;
  channel: StudioChannel;
  imageUrl: string | null;
  imageAlt: string | null;
  link: string | null;
  serp?: Serp | null;
  sender?: string;
}) {
  const [kind, setKind] = useState<PreviewKind>(previewFor(channel));
  const [lastChannel, setLastChannel] = useState(channel);
  if (lastChannel !== channel) {
    setLastChannel(channel);
    setKind(previewFor(channel));
  }
  const headline = fields.headline ?? '';
  const tags = (fields.hashtags ?? '').trim();
  const cta = fields.cta || 'Learn more';
  const short = fields.shortBody || fields.body || '';

  return (
    <div className="st-preview">
      <div className="st-preview-tabs" role="tablist" aria-label="Preview as">
        {previewKinds.map((k) => (
          <button
            key={k.id}
            type="button"
            role="tab"
            aria-selected={kind === k.id}
            className="st-preview-tab"
            onClick={() => setKind(k.id)}
          >
            {k.label}
          </button>
        ))}
      </div>
      <div
        className="st-preview-frame"
        role="tabpanel"
        aria-label={`${previewKinds.find((k) => k.id === kind)?.label} preview`}
      >
        {channel === 'sms' && kind === 'email' && (
          <div className="st-pv-sms">
            <p className="muted small">SMS ({(fields.shortBody || fields.body || '').length}/160)</p>
            <div className="st-pv-bubble">{fields.shortBody || fields.body || 'Your SMS will appear here.'}</div>
          </div>
        )}
        {(kind === 'linkedin' || kind === 'facebook') && (
          <article className={`st-pv-post ${kind}`}>
            <header className="st-pv-author">
              <span className="st-pv-avatar" aria-hidden="true">
                K
              </span>
              <span>
                <strong>{sender}</strong>
                <span className="muted small">
                  {kind === 'linkedin' ? 'Practice management software · Promoted' : 'Sponsored'}
                </span>
              </span>
            </header>
            <div className="st-pv-text">
              {headline && <p className="st-pv-strong">{headline}</p>}
              <Paragraphs text={fields.body} max={kind === 'linkedin' ? 600 : 400} />
              {tags && <p className="st-pv-tags">{tags}</p>}
            </div>
            <Picture url={imageUrl} alt={imageAlt} />
            <footer className="st-pv-linkbar">
              <span>
                <span className="muted small">{host(link)}</span>
                <strong>{cut(headline || 'Kavanii', 70)}</strong>
              </span>
              <span className="st-pv-cta">{cta}</span>
            </footer>
          </article>
        )}
        {kind === 'instagram' && (
          <article className="st-pv-post instagram">
            <header className="st-pv-author">
              <span className="st-pv-avatar" aria-hidden="true">
                K
              </span>
              <strong>kavanii</strong>
            </header>
            <Picture url={imageUrl} alt={imageAlt} square />
            <div className="st-pv-text">
              <p>
                <strong>kavanii</strong> {cut(fields.body, 300) || 'Your caption will appear here.'}
              </p>
              {tags && <p className="st-pv-tags">{tags}</p>}
            </div>
          </article>
        )}
        {kind === 'email' && channel !== 'sms' && (
          <article className="st-pv-email">
            <div className="st-pv-inbox">
              <strong>{sender}</strong>
              <span>
                <strong>{headline || 'Subject line'}</strong>
                <span className="muted"> — {cut(fields.shortBody || fields.body, 90)}</span>
              </span>
            </div>
            <div className="st-pv-email-body">
              <Picture url={imageUrl} alt={imageAlt} />
              <h3>{headline || 'Subject line'}</h3>
              <Paragraphs text={fields.body} />
              <span className="st-pv-button">{cta}</span>
            </div>
          </article>
        )}
        {kind === 'ad' && (
          <article className="st-pv-ad">
            <p className="small">
              <strong>Sponsored</strong> · {host(link)}
            </p>
            <p className="st-pv-ad-title">{cut(headline || 'Ad headline', 30)}</p>
            <p>{cut(short, 90) || 'Your ad description will appear here.'}</p>
          </article>
        )}
        {kind === 'landing' && (
          <article className="st-pv-landing">
            <div className="st-pv-hero">
              <div>
                <h3>{headline || 'Landing page headline'}</h3>
                <p>{cut(fields.shortBody || fields.body, 160)}</p>
                <span className="st-pv-button">{cta}</span>
              </div>
              <Picture url={imageUrl} alt={imageAlt} />
            </div>
            <div className="st-pv-landing-body">
              <Paragraphs text={fields.body} max={900} />
            </div>
          </article>
        )}
        {kind === 'seo' && (
          <article className="st-pv-serp">
            <p className="small st-pv-serp-url">{serp?.displayUrl ?? host(link)}</p>
            <p className="st-pv-serp-title">{serp?.title ?? cut(fields.pageTitle || headline || 'Page title', 60)}</p>
            <p className="small">
              {serp?.description ?? (cut(fields.metaDescription || fields.body, 155) || 'Meta description')}
            </p>
          </article>
        )}
      </div>
      <p className="muted small">An approximate preview. Each network shows posts a little differently.</p>
    </div>
  );
}
