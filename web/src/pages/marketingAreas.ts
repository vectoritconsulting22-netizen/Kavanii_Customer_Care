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
    id: 'command',
    label: 'Command centre',
    icon: 'check',
    purpose: 'What to do next across marketing and sales, how much runs on its own, and what it costs.',
    tabs: [
      { id: 'command', label: 'What to do next' },
      { id: 'automation', label: 'Automation' },
      { id: 'usage', label: 'Usage and cost' },
    ],
  },
  {
    id: 'strategy',
    label: 'Strategy scorecard',
    icon: 'flag',
    purpose:
      'The marketing strategy’s KPIs against target, the go/no-go checks and roadmap, what marketing costs, and the programmes behind it.',
    tabs: [
      { id: 'scorecard', label: 'Scorecard' },
      { id: 'roadmap', label: 'Roadmap & checks' },
      { id: 'costs', label: 'Costs & channels' },
      { id: 'strategy', label: 'Budget suggestions' },
      { id: 'satisfaction', label: 'Satisfaction (NPS)' },
      { id: 'partners', label: 'Partners' },
      { id: 'migrations', label: 'Migrations' },
      { id: 'conversions', label: 'Conversion feedback' },
    ],
  },
  {
    id: 'pipeline',
    label: 'Leads & prospects',
    icon: 'funnel',
    purpose: "Today's follow-ups, then find practices, review prospects, and work leads from first look to signed up.",
    tabs: [
      { id: 'today', label: 'Today' },
      { id: 'leads', label: 'Leads' },
      { id: 'prospects', label: 'Prospects' },
      { id: 'research', label: 'Market research' },
      { id: 'sales-calls', label: 'AI sales calls' },
      { id: 'scoring', label: 'Scoring' },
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
      { id: 'calendar', label: 'Calendar' },
      { id: 'blog', label: 'Blog schedule' },
      { id: 'media', label: 'Media library' },
      { id: 'social', label: 'Social posts & inbox' },
      { id: 'ab-tests', label: 'A/B tests' },
    ],
  },
  {
    id: 'outreach',
    label: 'Email, SMS & reviews',
    icon: 'send',
    purpose: 'Reach people who agreed to hear from us: audiences, sequences, journeys, email sends, SMS and review requests.',
    tabs: [
      { id: 'engage', label: 'Engage' },
      { id: 'journeys', label: 'Journeys' },
      { id: 'campaigns', label: 'Email sends' },
      { id: 'mailchimp', label: 'Mailchimp' },
      { id: 'review-history', label: 'Review history' },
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
      { id: 'link-outreach', label: 'Backlink outreach' },
      { id: 'ai-signals', label: 'AI referrals & crawlers' },
      { id: 'local', label: 'Google Business Profile' },
    ],
  },
  {
    id: 'results',
    label: 'Results & analytics',
    icon: 'chart',
    purpose: 'Progress to the customer target, the funnel, and what each campaign brings in: leads, costs, revenue and ad spend.',
    tabs: [
      { id: 'dashboard', label: 'Dashboard' },
      { id: 'web-insights', label: 'Website & chat' },
      { id: 'visitors', label: 'Live visitors' },
      { id: 'target', label: 'Growth target' },
      { id: 'results', label: 'Results' },
      { id: 'analytics', label: 'Analytics' },
      { id: 'ads', label: 'Ads' },
      { id: 'ad-changes', label: 'Ad changes' },
    ],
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
