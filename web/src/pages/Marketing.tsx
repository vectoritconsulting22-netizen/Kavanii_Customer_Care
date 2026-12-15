import { useEffect, useState } from 'react';
import { errorMessage, type Me } from '../api';
import { connections, canManageMarketing, canManageMarketingTab, runDaily, type Connections } from './marketingApi';
import { AutomationTab, CommandTab, UsageTab } from './marketingCommand';
import { CampaignsTab, ContentTab } from './marketingContent';
import { BlogTab } from './marketingBlog';
import { CalendarTab } from './marketingCalendar';
import { AdsTab, AnalyticsTab, CompetitorsTab, VisibilityTab } from './marketingInsights';
import { SeoAgentTab } from './marketingSeo';
import { LeadsTab, ResearchTab } from './marketingLeads';
import { TodayTab } from './marketingPipeline';
import { DashboardTab } from './marketingDashboard';
import { MediaTab } from './marketingMedia';
import { BoardTab, ProgramsTab } from './marketingStudio';
import { ProspectsTab } from './marketingProspects';
import { EngageTab } from './marketingEngage';
import { JourneysTab } from './marketingJourneys';
import { ResultsTab } from './marketingResults';
import { TargetTab } from './marketingTarget';
import { SalesCallsTab } from './marketingSalesCalls';
import { LinkOutreachTab, MailchimpTab, ReviewHistoryTab } from './marketingP2Email';
import { AiSignalsTab, LocalTab, SocialTab } from './marketingSocial';
import { AdChangesTab } from './marketingAdChanges';
import { AbTestsTab } from './marketingAbTests';
import { StrategyTab } from './marketingStrategy';
import { CostsTab, RoadmapTab, ScorecardTab } from './marketingScorecard';
import { ConversionsTab, MigrationsTab, PartnersTab, SatisfactionTab } from './marketingStrategyOps';
import { ScoringTab, WebInsightsTab } from './marketingWebInsights';
import { LiveVisitorsTab } from './marketingLiveVisitors';
import { ErrorText, PageHeader, Skeleton } from './marketingShared';
import { defaultMarketingTab, marketingAreaOf } from './marketingAreas';
import './marketing.css';

/**
 * One Marketing area (see marketingAreas): its heading, its own tabs and the tab's screen. Addresses are
 * #/marketing/<tab>[/...]: leads, prospects, research, programs, board, content, media, engage, campaigns (email sends),
 * seo, visibility, competitors, results, analytics and ads.
 */
export function MarketingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id, ...more] = subPath.split('/');
  const extra = more[0];
  const area = marketingAreaOf(section);
  const tab = area.tabs.some((t) => t.id === section) ? section : defaultMarketingTab;
  const [conn, setConn] = useState<Connections | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [daily, setDaily] = useState<string | null>(null);
  const manageAll = canManageMarketing(me);
  const manage = canManageMarketingTab(me, tab);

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
        title={area.label}
        purpose={area.purpose}
        actions={
          manageAll && (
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
      {area.tabs.length > 1 && (
        <nav aria-label={area.label} className="tabs mkt-tabs">
          {area.tabs.map((t) => (
            <a key={t.id} href={`#/marketing/${t.id}`} aria-current={tab === t.id ? 'page' : undefined}>
              {t.label}
            </a>
          ))}
        </nav>
      )}
      <ErrorText error={error} />
      {!conn && !error && <Skeleton rows={4} variant="table" label="Loading marketing…" />}
      {conn && (
        <>
          {tab === 'research' && <ResearchTab conn={conn} />}
          {tab === 'prospects' && <ProspectsTab conn={conn} manage={manage} />}
          {tab === 'today' && <TodayTab me={me} />}
          {tab === 'leads' && <LeadsTab me={me} conn={conn} id={id} />}
          {tab === 'competitors' && <CompetitorsTab conn={conn} manage={manage} />}
          {tab === 'seo' && <SeoAgentTab conn={conn} manage={manage} sub={id} />}
          {tab === 'analytics' && <AnalyticsTab conn={conn} />}
          {tab === 'ads' && <AdsTab conn={conn} />}
          {tab === 'visibility' && <VisibilityTab conn={conn} manage={manage} />}
          {tab === 'content' && <ContentTab conn={conn} manage={manage} id={id} />}
          {tab === 'programs' && (
            <ProgramsTab me={me} conn={conn} manage={manage} rest={[id, ...more].filter(Boolean)} />
          )}
          {tab === 'board' && <BoardTab manage={manage} rest={[id, ...more].filter(Boolean)} />}
          {tab === 'media' && <MediaTab manage={manage} />}
          {tab === 'blog' && <BlogTab />}
          {tab === 'calendar' && <CalendarTab manage={manage} />}
          {tab === 'campaigns' && <CampaignsTab conn={conn} manage={manage} id={id} />}
          {tab === 'engage' && <EngageTab manage={manage} sub={id} id={extra} />}
          {tab === 'journeys' && <JourneysTab manage={manage} id={id} />}
          {tab === 'dashboard' && <DashboardTab />}
          {tab === 'results' && <ResultsTab manage={manage} />}
          {tab === 'target' && <TargetTab manage={manage} />}
          {tab === 'command' && <CommandTab me={me} />}
          {tab === 'automation' && <AutomationTab />}
          {tab === 'usage' && <UsageTab />}
          {tab === 'sales-calls' && <SalesCallsTab />}
          {tab === 'mailchimp' && <MailchimpTab manage={manage} />}
          {tab === 'review-history' && <ReviewHistoryTab manage={manage} />}
          {tab === 'link-outreach' && <LinkOutreachTab manage={manage} />}
          {tab === 'social' && <SocialTab manage={manage} />}
          {tab === 'local' && <LocalTab manage={manage} />}
          {tab === 'ai-signals' && <AiSignalsTab manage={manage} />}
          {tab === 'ad-changes' && <AdChangesTab manage={manage} />}
          {tab === 'ab-tests' && <AbTestsTab manage={manage} id={id} />}
          {tab === 'strategy' && <StrategyTab />}
          {tab === 'scorecard' && <ScorecardTab manage={manage} />}
          {tab === 'roadmap' && <RoadmapTab manage={manage} />}
          {tab === 'costs' && <CostsTab manage={manage} />}
          {tab === 'satisfaction' && <SatisfactionTab />}
          {tab === 'partners' && <PartnersTab />}
          {tab === 'migrations' && <MigrationsTab canDelete={manageAll} />}
          {tab === 'conversions' && <ConversionsTab manage={manage} />}
          {tab === 'web-insights' && <WebInsightsTab me={me} />}
          {tab === 'visitors' && <LiveVisitorsTab me={me} />}
          {tab === 'scoring' && <ScoringTab me={me} />}
        </>
      )}
    </>
  );
}
