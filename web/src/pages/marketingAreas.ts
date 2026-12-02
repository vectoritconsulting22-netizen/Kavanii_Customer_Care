// Marketing is split into areas, each its own entry in the sidebar's Growth group, so nobody faces fifteen tabs at once.
// Addresses stay #/marketing/<tab>[/...]; the area is worked out from the tab, so old links and bookmarks still work.
import type { IconName } from './shellIcons';

export interface MarketingTab {
  id: string;
  label: string;
}

export interface MarketingArea {
  id: string;
  label: string;
  icon: IconName;
  purpose: string;
  tabs: MarketingTab[];
}

export const marketingAreas: MarketingArea[] = [
  {
    id: 'pipeline',
    label: 'Leads & prospects',
    icon: 'funnel',
    purpose: 'Find practices, review prospects, and qualify and hand over your leads.',
    tabs: [
      { id: 'leads', label: 'Leads' },
      { id: 'prospects', label: 'Prospects' },
      { id: 'research', label: 'Market research' },
    ],
  },
  {
    id: 'campaigns',
    label: 'Campaigns & content',
    icon: 'campaign',
    purpose: 'Plan approved campaigns, make their content in the studio, and keep images and videos in one place.',
    tabs: [
      { id: 'programs', label: 'Campaigns' },
      { id: 'board', label: 'Content board' },
      { id: 'content', label: 'Content' },
      { id: 'media', label: 'Media library' },
    ],
  },
  {
    id: 'outreach',
    label: 'Email, SMS & reviews',
    icon: 'send',
    purpose: 'Reach people who agreed to hear from us: audiences, sequences, email sends, SMS and review requests.',
    tabs: [
      { id: 'engage', label: 'Engage' },
      { id: 'campaigns', label: 'Email sends' },
    ],
  },
  {
    id: 'search',
    label: 'SEO & visibility',
    icon: 'globe',
    purpose: 'How Kavanii shows up in Google and AI answers, and what competitors are doing.',
    tabs: [
      { id: 'seo', label: 'SEO' },
      { id: 'visibility', label: 'AI search visibility' },
      { id: 'competitors', label: 'Competitors' },
    ],
  },
  {
    id: 'results',
    label: 'Results & analytics',
    icon: 'chart',
    purpose: 'What each campaign brings in: leads, cost per lead, website analytics and ad spend.',
    tabs: [
      { id: 'results', label: 'Results' },
      { id: 'analytics', label: 'Analytics' },
      { id: 'ads', label: 'Ads' },
    ],
  },
  {
    id: 'settings',
    label: 'Growth settings',
    icon: 'key',
    purpose: 'Connect OpenAI, the website (GitHub), Twilio, email, Google and Google Ads: everything Growth needs.',
    tabs: [{ id: 'settings', label: 'Settings' }],
  },
];

export const defaultMarketingTab = marketingAreas[0].tabs[0].id;

/** The area a tab belongs to; an unknown or empty tab opens the first area. */
export function marketingAreaOf(tab: string | undefined): MarketingArea {
  return marketingAreas.find((a) => a.tabs.some((t) => t.id === tab)) ?? marketingAreas[0];
}

export function marketingTabLabel(tab: string | undefined): string | undefined {
  return marketingAreas.flatMap((a) => a.tabs).find((t) => t.id === tab)?.label;
}

/** "#/marketing/<the area's first tab>". */
export function marketingAreaHref(area: MarketingArea): string {
  return `#/marketing/${area.tabs[0].id}`;
}
