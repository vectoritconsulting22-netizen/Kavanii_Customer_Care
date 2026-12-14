// Back Office Help (docs/backoffice-smart-help-plan.md): the guide to using the Back Office, its search and Ask.
import { api } from '../api';

export interface HelpFaq {
  q: string;
  a: string;
}

export interface HelpScreen {
  route: string;
  label: string;
  area: string;
  purpose: string;
  canOpen: boolean;
  needs: string[];
  guides: string[];
}

export interface HelpGuide {
  key: string;
  title: string;
  area: string;
  screen: string;
  /** The person can open the screen this guide is on. */
  canOpen: boolean;
  /** The person holds the access the guide's task needs. */
  canDo: boolean;
  needs: string[];
  starter: boolean;
  summary: string;
  steps: string[];
  tips: string[];
  faqs: HelpFaq[];
  questions: string[];
  keywords: string[];
  related: string[];
}

export interface HelpTerm {
  term: string;
  meaning: string;
  screen: string | null;
}

export interface HelpCatalogue {
  askAvailable: boolean;
  askOffReason: string | null;
  seesGaps: boolean;
  seesKnowledge: boolean;
  screens: HelpScreen[];
  guides: HelpGuide[];
  terms: HelpTerm[];
}

export interface HelpLink {
  label: string;
  href: string;
}

export type HelpOutcome = 'answered' | 'not-covered' | 'not-available' | 'search-only';

export interface HelpAnswer {
  id: string | null;
  outcome: HelpOutcome;
  answer: string | null;
  steps: string[];
  note: string | null;
  sources: string[];
  links: HelpLink[];
  elsewhere: HelpLink[];
  error: string | null;
}

export interface HelpGap {
  id: string;
  createdUtc: string;
  screen: string | null;
  screenLabel: string | null;
  question: string;
  outcome: HelpOutcome;
  rating: number | null;
  feedbackNote: string | null;
  answer: string | null;
}

export interface HelpGaps {
  asked: number;
  answered: number;
  notCovered: number;
  helpful: number;
  notHelpful: number;
  groups: { screen: string | null; label: string; count: number; items: HelpGap[] }[];
}

let cached: Promise<HelpCatalogue> | null = null;

/** The catalogue changes only with a release, so one fetch per page load is enough. */
export function loadHelpCatalogue(): Promise<HelpCatalogue> {
  cached ??= api<HelpCatalogue>('/api/help/catalogue').catch((e) => {
    cached = null;
    throw e;
  });
  return cached;
}

export const askHelp = (question: string, route: string) =>
  api<HelpAnswer>('/api/help/ask', { method: 'POST', body: { question, route } });

export const rateHelpAnswer = (id: string, helpful: boolean, note?: string) =>
  api<void>(`/api/help/answers/${id}/feedback`, { method: 'POST', body: { helpful, note: note ?? null } });

export const loadHelpGaps = () => api<HelpGaps>('/api/help/gaps');

/** The current address without "#/", such as "billing/money". */
export function currentRoute(): string {
  return window.location.hash.replace(/^#\/?/, '').split('?')[0];
}

/** The screen for an address: the longest written route it starts with ("billing/accounts/3f2a" → "billing/accounts"). */
export function screenFor(catalogue: HelpCatalogue, route: string): HelpScreen | null {
  const parts = route.split('/').filter(Boolean);
  for (let n = parts.length; n > 0; n--) {
    const r = parts.slice(0, n).join('/').toLowerCase();
    const s = catalogue.screens.find((x) => x.route.toLowerCase() === r);
    if (s) return s;
  }
  return null;
}

// ---------- Search (the same scoring as HelpCatalogue.Search on the server) ----------

const stopWords = new Set(
  (
    'a an and are can do does for from get how i in is it me my of on or the this to we what when where which who why ' +
    'with you our be should there into at by find see use using back office'
  ).split(' '),
);

function stem(w: string): string {
  if (w.length > 5 && w.endsWith('ing')) return w.slice(0, -3);
  if (w.length > 4 && w.endsWith('ies')) return w.slice(0, -3) + 'y';
  if (w.length > 3 && w.endsWith('s') && !w.endsWith('ss')) return w.slice(0, -1);
  return w;
}

export function helpWords(text: string): Set<string> {
  const out = new Set<string>();
  for (const w of text.toLowerCase().replace(/’/g, "'").match(/[a-z0-9]+/g) ?? []) {
    if (!stopWords.has(w)) out.add(stem(w));
  }
  return out;
}

interface Indexed {
  guide: HelpGuide;
  title: Set<string>;
  asked: Set<string>;
  keys: Set<string>;
  body: Set<string>;
}

const indexes = new WeakMap<HelpCatalogue, Indexed[]>();

function indexOf(catalogue: HelpCatalogue): Indexed[] {
  let index = indexes.get(catalogue);
  if (!index) {
    index = catalogue.guides.map((g) => ({
      guide: g,
      title: helpWords(g.title),
      asked: helpWords(g.questions.join(' ')),
      keys: helpWords(g.keywords.join(' ')),
      body: helpWords(
        [g.summary, ...g.steps, ...g.tips, ...g.faqs.map((f) => `${f.q} ${f.a}`)].join(' '),
      ),
    }));
    indexes.set(catalogue, index);
  }
  return index;
}

export function searchHelp(catalogue: HelpCatalogue, query: string, take = 8): HelpGuide[] {
  const words = [...helpWords(query)];
  if (words.length === 0) return [];
  return indexOf(catalogue)
    .map((x) => {
      let score = 0;
      let hit = 0;
      for (const w of words) {
        // The last word may still be being typed: let it match the start of a word.
        const has = (set: Set<string>) =>
          set.has(w) || (w === words[words.length - 1] && w.length >= 3 && [...set].some((s) => s.startsWith(w)));
        const s = (has(x.title) ? 3 : 0) + (has(x.asked) ? 3 : 0) + (has(x.keys) ? 2 : 0) + (has(x.body) ? 0.5 : 0);
        if (s > 0) hit++;
        score += s;
      }
      return { guide: x.guide, score: hit === 0 ? 0 : (score * hit) / words.length };
    })
    .filter((x) => x.score > 0)
    .sort((a, b) => b.score - a.score || a.guide.title.localeCompare(b.guide.title))
    .slice(0, take)
    .map((x) => x.guide);
}

export function searchTerms(catalogue: HelpCatalogue, query: string): HelpTerm[] {
  const q = query.trim().toLowerCase();
  if (q.length < 2) return [];
  return catalogue.terms.filter((t) => t.term.toLowerCase() === q || t.term.toLowerCase().startsWith(q)).slice(0, 3);
}
