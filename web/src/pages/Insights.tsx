import { useEffect, useState } from 'react';
import { P, can, errorMessage, type Me } from '../api';
import { getOverview, type InsightsOverview } from './insightsApi';
import { AskView } from './insightsAsk';
import { HealthView } from './insightsHealth';
import { ForecastView } from './insightsForecast';
import { FollowUpsView } from './insightsFollowUps';
import { AiSettingsView } from './insightsAi';
import { PageHeader, Skeleton } from './marketingShared';
import './insights.css';

type Tab = 'ask' | 'health' | 'forecast' | 'follow-ups' | 'ai';

/** Ask & insights (#/insights/...): questions answered from the Back Office's data, health, forecast, follow-ups. */
export function InsightsPage({ me, subPath }: { me: Me; subPath: string }) {
  const [overview, setOverview] = useState<InsightsOverview | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    getOverview()
      .then(setOverview)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  const tabs: { id: Tab; label: string; show: boolean }[] = [
    { id: 'ask', label: 'Ask', show: true },
    { id: 'health', label: 'Customer health', show: true },
    { id: 'forecast', label: 'Forecast', show: overview?.seesMoney ?? false },
    { id: 'follow-ups', label: 'Follow-ups', show: overview?.canFollowUp ?? false },
    { id: 'ai', label: 'AI settings & usage', show: can(me, P.aiAdminView) },
  ];
  const visible = tabs.filter((t) => t.show);
  const requested = (subPath.split('/')[0] || 'ask') as Tab;
  const tab = visible.some((t) => t.id === requested) ? requested : 'ask';

  return (
    <>
      <PageHeader
        title="Ask & insights"
        purpose="Ask questions of the Back Office's own figures, and see customer health, the forecast and who to follow up."
      />
      <nav aria-label="Insights" className="tabs">
        {visible.map((t) => (
          <a key={t.id} href={`#/insights/${t.id}`} aria-current={tab === t.id ? 'page' : undefined}>
            {t.label}
          </a>
        ))}
      </nav>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!overview && !error && <Skeleton rows={4} label="Loading insights…" />}
      {overview && tab === 'ask' && <AskView overview={overview} />}
      {overview && tab === 'health' && <HealthView overview={overview} />}
      {overview && tab === 'forecast' && <ForecastView overview={overview} />}
      {overview && tab === 'follow-ups' && <FollowUpsView overview={overview} />}
      {overview && tab === 'ai' && <AiSettingsView />}
    </>
  );
}
