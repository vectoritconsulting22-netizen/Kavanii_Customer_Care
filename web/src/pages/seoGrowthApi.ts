// Search Console opportunities, the keyword-to-page register, technical SEO and the content refresh queue.
import { api } from '../api';

const base = '/api/marketing';

// ---------- Search opportunities ----------

export interface LowCtrPage {
  page: string;
  impressions: number;
  clicks: number;
  ctr: number;
  position: number;
  expectedCtr: number;
}

export interface StrikingQuery {
  query: string;
  page: string;
  impressions: number;
  clicks: number;
  position: number;
}

export interface DecliningPage {
  page: string;
  clicks: number;
  previousClicks: number;
  changePercent: number;
  position: number;
  previousPosition: number;
}

export interface CannibalQuery {
  query: string;
  impressions: number;
  pages: { page: string; impressions: number; clicks: number; position: number }[];
}

export interface SearchOpportunityReport {
  hasData: boolean;
  from: string | null;
  to: string | null;
  fetchedUtc: string | null;
  lowCtr: LowCtrPage[];
  strikingDistance: StrikingQuery[];
  declining: DecliningPage[];
  cannibalisation: CannibalQuery[];
  notes: string[];
}

export interface SearchOpportunities {
  connected: boolean;
  report: SearchOpportunityReport;
}

export interface KeywordPageRow {
  id: string;
  keyword: string;
  targetUrl: string | null;
  rankingUrl: string | null;
  position: number | null;
  impressions: number | null;
  clicks: number | null;
  pagesShowing: number;
  note: string | null;
  updatedBy: string | null;
  updatedUtc: string;
  checkedUtc: string | null;
  mismatch: boolean;
  cannibalised: boolean;
}

export const getSearchOpportunities = () => api<SearchOpportunities>(`${base}/seo/opportunities`);
export const refreshSearchOpportunities = () =>
  api<SearchOpportunities>(`${base}/seo/opportunities/refresh`, { method: 'POST' });
export const getKeywordRegister = () => api<{ items: KeywordPageRow[] }>(`${base}/seo/register`);
export const saveKeywordPage = (keyword: string, targetUrl: string | null, note: string | null) =>
  api<KeywordPageRow>(`${base}/seo/register`, { method: 'PUT', body: { keyword, targetUrl, note } });
export const deleteKeywordPage = (id: string) => api<void>(`${base}/seo/register/${id}`, { method: 'DELETE' });

export interface ExistingPage {
  keyword: string;
  url: string;
  position: number | null;
  impressions: number | null;
  why: string;
}

export const getExistingPage = (keyword: string) =>
  api<{ existing: ExistingPage | null }>(`${base}/seo/existing-page?keyword=${encodeURIComponent(keyword)}`);

// ---------- Technical ----------

export interface TechnicalPage {
  siteId: string;
  url: string;
  statusCode: number;
  depth: number | null;
  inlinks: number;
  inSitemap: boolean;
  wordCount: number;
}

export interface PageSpeedRow {
  siteId: string;
  url: string;
  score: number | null;
  lcpMs: number | null;
  inpMs: number | null;
  cls: number | null;
  fieldData: boolean;
  overall: string | null;
  checkedUtc: string;
  lcpPoor: boolean;
  inpPoor: boolean;
  clsPoor: boolean;
}

export interface TechnicalSeo {
  pages: TechnicalPage[];
  depth: { label: string; count: number }[];
  maxDepth: number;
  speed: PageSpeedRow[];
  note: string;
}

export const getTechnicalSeo = () => api<TechnicalSeo>(`${base}/seo/technical`);

// ---------- Content refresh ----------

export type RefreshStatus = 'queued' | 'in-progress' | 'refreshed' | 'measured' | 'dismissed';

export interface RefreshItem {
  id: string;
  url: string;
  contentId: string | null;
  title: string | null;
  reason: string;
  status: RefreshStatus;
  note: string | null;
  beforeClicks: number | null;
  beforeImpressions: number | null;
  beforePosition: number | null;
  beforeFrom: string | null;
  beforeTo: string | null;
  peakClicks: number | null;
  refreshedUtc: string | null;
  refreshedBy: string | null;
  afterClicks: number | null;
  afterImpressions: number | null;
  afterPosition: number | null;
  afterFrom: string | null;
  afterTo: string | null;
  createdBy: string;
  createdUtc: string;
  updatedUtc: string;
  measure: {
    clicksChange: number | null;
    clicksChangePercent: number | null;
    positionChange: number | null;
    summary: string;
  } | null;
  links: { fromUrl: string; fromTitle: string | null; anchor: string; why: string }[];
}

export interface ContentRefreshView {
  hasData: boolean;
  from: string | null;
  to: string | null;
  decaying: (DecliningPage & { content: { id: string; title: string } | null; queued: boolean })[];
  items: RefreshItem[];
  hasCrawl: boolean;
  note: string;
}

export const refreshStatusLabels: Record<RefreshStatus, string> = {
  queued: 'Queued',
  'in-progress': 'In progress',
  refreshed: 'Refreshed: measuring',
  measured: 'Measured',
  dismissed: 'Dismissed',
};

export const getContentRefresh = () => api<ContentRefreshView>(`${base}/content-refresh`);
export const queueContentRefresh = (url: string, reason?: string) =>
  api<{ id: string }>(`${base}/content-refresh`, { method: 'POST', body: { url, reason } });
export const setContentRefreshStatus = (id: string, status: RefreshStatus, note?: string) =>
  api<{ id: string; status: RefreshStatus }>(`${base}/content-refresh/${id}/status`, {
    method: 'POST',
    body: { status, note },
  });
