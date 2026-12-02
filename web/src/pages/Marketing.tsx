import { useEffect, useState } from 'react';
import { errorMessage, type Me } from '../api';
import { connections, canManageMarketing, runDaily, type Connections } from './marketingApi';
import { CampaignsTab, ContentTab } from './marketingContent';
import { AdsTab, AnalyticsTab, CompetitorsTab, VisibilityTab } from './marketingInsights';
import { SeoAgentTab } from './marketingSeo';
import { LeadsTab, ResearchTab } from './marketingLeads';
import { MediaTab } from './marketingMedia';
import { BoardTab, ProgramsTab } from './marketingStudio';
import { ProspectsTab } from './marketingProspects';
import { EngageTab } from './marketingEngage';
import { ResultsTab } from './marketingResults';
import { ErrorText, PageHeader, Skeleton } from './marketingShared';
import './marketing.css';

const tabs = [
  { id: 'research', label: 'Market research' },
  { id: 'prospects', label: 'Prospects' },
  { id: 'leads', label: 'Leads' },
  { id: 'competitors', label: 'Competitors' },
  { id: 'seo', label: 'SEO' },
  { id: 'analytics', label: 'Analytics' },
  { id: 'ads', label: 'Ads' },
  { id: 'visibility', label: 'AI search visibility' },
  { id: 'programs', label: 'Campaigns' },
  { id: 'board', label: 'Content board' },
  { id: 'media', label: 'Media library' },
  { id: 'content', label: 'Content' },
  { id: 'campaigns', label: 'Email sends' },
  { id: 'engage', label: 'Engage' },
  { id: 'results', label: 'Results' },
] as const;
type TabId = (typeof tabs)[number]['id'];

/** Market research, leads, competitors, SEO, analytics, ads, AI visibility, campaigns (briefs and the studio), media, content and email sends. */
export function MarketingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id, ...more] = subPath.split('/');
  const extra = more[0];
  const tab: TabId = tabs.some((t) => t.id === section) ? (section as TabId) : 'leads';
  const [conn, setConn] = useState<Connections | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [daily, setDaily] = useState<string | null>(null);
  const manage = canManageMarketing(me);

  useEffect(() => {
    connections()
      .then(setConn)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  async function runUpkeep() {
    setDaily('Running…');
    try {
      const r = await runDaily();
      setDaily(
        `Done: ${r.placesRefreshed} places refreshed, ${r.placesCleared} expired places cleared, ` +
          `${r.keywordsSnapshotted} keyword snapshots, ${r.leadsLinked} won leads linked to customers, ` +
          `${r.leadsRescored} leads re-scored.${r.searchConsoleError ? ` Search Console: ${r.searchConsoleError}` : ''}`,
      );
    } catch (e) {
      setDaily(errorMessage(e));
    }
  }

  return (
    <>
      <PageHeader
        title="Marketing"
        purpose={
          'Find practices, work your leads, plan approved campaigns and make their content, run consent-checked email, ' +
          'SMS and review requests, and see what each campaign brings in.'
        }
        actions={
          manage && (
            <button type="button" className="secondary" onClick={runUpkeep} disabled={daily === 'Running…'}>
              Run daily upkeep now
            </button>
          )
        }
      />
      {daily && (
        <p className="notice" role="status">
          {daily}
        </p>
      )}
      <nav aria-label="Marketing" className="tabs mkt-tabs">
        {tabs.map((t) => (
          <a key={t.id} href={`#/marketing/${t.id}`} aria-current={tab === t.id ? 'page' : undefined}>
            {t.label}
          </a>
        ))}
      </nav>
      <ErrorText error={error} />
      {!conn && !error && <Skeleton rows={4} variant="table" label="Loading marketing…" />}
      {conn && (
        <>
          {tab === 'research' && <ResearchTab conn={conn} />}
          {tab === 'prospects' && <ProspectsTab conn={conn} manage={manage} />}
          {tab === 'leads' && <LeadsTab me={me} conn={conn} id={id} />}
          {tab === 'competitors' && <CompetitorsTab conn={conn} manage={manage} />}
          {tab === 'seo' && <SeoAgentTab conn={conn} manage={manage} sub={id} />}
          {tab === 'analytics' && <AnalyticsTab conn={conn} />}
          {tab === 'ads' && <AdsTab conn={conn} />}
          {tab === 'visibility' && <VisibilityTab conn={conn} manage={manage} />}
          {tab === 'content' && <ContentTab conn={conn} manage={manage} id={id} />}
          {tab === 'programs' && <ProgramsTab me={me} conn={conn} manage={manage} rest={[id, ...more].filter(Boolean)} />}
          {tab === 'board' && <BoardTab manage={manage} rest={[id, ...more].filter(Boolean)} />}
          {tab === 'media' && <MediaTab manage={manage} />}
          {tab === 'campaigns' && <CampaignsTab conn={conn} manage={manage} id={id} />}
          {tab === 'engage' && <EngageTab manage={manage} sub={id} id={extra} />}
          {tab === 'results' && <ResultsTab manage={manage} />}
        </>
      )}
    </>
  );
}
