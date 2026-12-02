import { useEffect, useState } from 'react';
import { errorMessage, type Me } from '../api';
import { connections, canManageMarketing, runDaily, type Connections } from './marketingApi';
import { CampaignsTab, ContentTab } from './marketingContent';
import { EngageTab } from './marketingEngage';
import { AdsTab, AnalyticsTab, CompetitorsTab, SeoTab, VisibilityTab } from './marketingInsights';
import { LeadsTab, ResearchTab } from './marketingLeads';
import { ResultsTab } from './marketingResults';
import { ErrorText, PageHeader, Skeleton } from './marketingShared';
import './marketing.css';

const tabs = [
  { id: 'research', label: 'Market research' },
  { id: 'leads', label: 'Leads' },
  { id: 'competitors', label: 'Competitors' },
  { id: 'seo', label: 'SEO' },
  { id: 'analytics', label: 'Analytics' },
  { id: 'ads', label: 'Ads' },
  { id: 'visibility', label: 'AI search visibility' },
  { id: 'content', label: 'Content' },
  { id: 'campaigns', label: 'Campaigns' },
  { id: 'engage', label: 'Engage' },
  { id: 'results', label: 'Results' },
] as const;
type TabId = (typeof tabs)[number]['id'];

/** Phase 4: market research, leads, competitors, SEO, analytics, ads, AI visibility, content and campaigns. */
export function MarketingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id, extra] = subPath.split('/');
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
          'Find practices, work your leads, watch search and ads, run consent-checked email, SMS and review ' +
          'requests, and see what each campaign brings in.'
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
          {tab === 'leads' && <LeadsTab me={me} conn={conn} id={id} />}
          {tab === 'competitors' && <CompetitorsTab conn={conn} manage={manage} />}
          {tab === 'seo' && <SeoTab conn={conn} manage={manage} />}
          {tab === 'analytics' && <AnalyticsTab conn={conn} />}
          {tab === 'ads' && <AdsTab conn={conn} />}
          {tab === 'visibility' && <VisibilityTab conn={conn} manage={manage} />}
          {tab === 'content' && <ContentTab conn={conn} manage={manage} id={id} />}
          {tab === 'campaigns' && <CampaignsTab conn={conn} manage={manage} id={id} />}
          {tab === 'engage' && <EngageTab manage={manage} sub={id} id={extra} />}
          {tab === 'results' && <ResultsTab manage={manage} />}
        </>
      )}
    </>
  );
}
