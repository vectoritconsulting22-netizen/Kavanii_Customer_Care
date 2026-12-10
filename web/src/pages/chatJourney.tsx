// The "Website visit" and "What we learned" card on a website chat (Support → Chats): the pages seen before chatting,
// where the visitor came from, and the sales facts the chat picked up (never anything clinical).
import { useEffect, useState } from 'react';
import { bandLabel, bandTone, getChatJourney, type ChatJourney } from './webInsightsApi';

const seconds = (n: number) => (n >= 60 ? `${Math.round(n / 60)} min` : `${n} s`);

export function ChatJourneyCard({ chatId }: { chatId: string }) {
  const [data, setData] = useState<ChatJourney | null>(null);
  useEffect(() => {
    let live = true;
    setData(null);
    getChatJourney(chatId)
      .then((d) => live && setData(d))
      .catch(() => live && setData(null));
    return () => {
      live = false;
    };
  }, [chatId]);
  if (!data || (!data.journey && !data.profile)) return null;
  const j = data.journey;
  const p = data.profile;
  return (
    <>
      {j && (
        <>
          <h3>Website visit</h3>
          <dl className="chats-facts">
            <dt>Came from</dt>
            <dd>
              {[j.channel, j.source, j.campaign && `campaign ${j.campaign}`].filter(Boolean).join(' · ') || 'Direct'}
            </dd>
            <dt>Where</dt>
            <dd>{[j.city, j.region].filter(Boolean).join(', ') || 'Not known'}{j.device ? ` · ${j.device}` : ''}</dd>
            <dt>Visit</dt>
            <dd>
              {j.pageViews} page{j.pageViews === 1 ? '' : 's'}, {seconds(j.engagedSeconds)}
              {j.pricingViews > 0 ? ', saw pricing' : ''}
              {j.returning ? ', came back' : ''}
              {j.bookingClicked ? ', clicked to book' : ''}
            </dd>
          </dl>
          {j.pages.length > 0 && (
            <ol className="small chats-journey">
              {j.pages.map((pg, i) => (
                <li key={i} title={pg.title ?? undefined}>
                  {pg.path}
                </li>
              ))}
            </ol>
          )}
        </>
      )}
      {p && !p.customer && (
        <>
          <h3>What we learned</h3>
          <dl className="chats-facts">
            <dt>Practice</dt>
            <dd>
              {p.practiceName ? `${p.practiceName} · ` : ''}
              {p.practiceTypeLabel}
              {p.comingSoon ? ' (coming soon: interest recorded)' : ''}
            </dd>
            {p.practitioners != null && (
              <>
                <dt>Size</dt>
                <dd>
                  {p.practitioners === 1 ? 'Solo' : `${p.practitioners} practitioners`}
                  {p.locations != null && p.locations > 1 ? `, ${p.locations} locations` : ''}
                </dd>
              </>
            )}
            {p.software && (
              <>
                <dt>Uses now</dt>
                <dd>{p.software}</dd>
              </>
            )}
            {p.features.length > 0 && (
              <>
                <dt>Asked about</dt>
                <dd>{p.features.join(', ')}</dd>
              </>
            )}
            {p.pains.length > 0 && (
              <>
                <dt>Not working</dt>
                <dd>{p.pains.join(', ')}</dd>
              </>
            )}
            {p.timeframe && (
              <>
                <dt>Timing</dt>
                <dd>{p.timeframe}</dd>
              </>
            )}
            <dt>Marketing</dt>
            <dd>
              {p.emailConsent || p.smsConsent
                ? `Agreed to ${[p.emailConsent && 'email', p.smsConsent && 'SMS'].filter(Boolean).join(' and ')}`
                : 'No permission given'}
            </dd>
          </dl>
          {p.leadId && (
            <p className="small">
              <a href={`#/marketing/leads/${p.leadId}`} className={`badge ${bandTone(p.leadBand)}`}>
                {bandLabel(p.leadBand) ?? 'Open'} lead{p.leadScore != null ? ` · score ${p.leadScore}` : ''}
              </a>
            </p>
          )}
          {p.summary && (
            <p className="small">
              {p.summary}
              {p.aiSummary ? <span className="muted"> (AI summary)</span> : null}
            </p>
          )}
          {p.nextStep && <p className="small"><strong>Next:</strong> {p.nextStep}</p>}
          {p.clinicalMessages > 0 && (
            <p className="small muted">
              {p.clinicalMessages} message{p.clinicalMessages === 1 ? '' : 's'} mentioned a patient and {p.clinicalMessages === 1 ? 'was' : 'were'} left out.
            </p>
          )}
        </>
      )}
    </>
  );
}
