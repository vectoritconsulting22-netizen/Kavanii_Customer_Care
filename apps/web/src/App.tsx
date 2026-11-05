import { useQuery } from '@tanstack/react-query';
import { useState, type ChangeEvent } from 'react';
import { strings } from './strings';
import { applyThemeChoice, readThemeChoice, THEME_CHOICES, type ThemeChoice } from './theme';

async function fetchHealth(): Promise<{ status: string }> {
  const response = await fetch('/health');
  if (!response.ok) throw new Error(`Health check returned ${response.status}`);
  return (await response.json()) as { status: string };
}

function ApiStatus() {
  const { isPending, isError, refetch } = useQuery({
    queryKey: ['health'],
    queryFn: fetchHealth,
    retry: false,
    refetchInterval: 30_000,
  });
  const text = strings.apiStatus;

  return (
    <section aria-labelledby="status-heading" className="card p-4">
      <h2 id="status-heading" className="mb-3 text-base">
        {text.title}
      </h2>
      <div className="flex items-center justify-between gap-3" role="status">
        <span>{text.label}</span>
        {isPending ? (
          <span className="status" data-tone="info">
            {text.loading}
          </span>
        ) : isError ? (
          <span className="status" data-tone="danger">
            {text.error}
          </span>
        ) : (
          <span className="status" data-tone="success">
            {text.ok}
          </span>
        )}
      </div>
      {isError && (
        <div className="mt-3">
          <p className="mb-2 text-text-muted">{text.errorHelp}</p>
          <button type="button" className="control font-medium" onClick={() => void refetch()}>
            {text.retry}
          </button>
        </div>
      )}
    </section>
  );
}

function ThemeSelect() {
  const [choice, setChoice] = useState<ThemeChoice>(readThemeChoice);
  const onChange = (event: ChangeEvent<HTMLSelectElement>) => {
    const next = event.target.value as ThemeChoice;
    setChoice(next);
    applyThemeChoice(next);
  };

  return (
    <label className="flex items-center gap-2">
      <span className="text-text-muted">{strings.theme.label}</span>
      <select className="control" value={choice} onChange={onChange}>
        {THEME_CHOICES.map((option) => (
          <option key={option} value={option}>
            {strings.theme[option]}
          </option>
        ))}
      </select>
    </label>
  );
}

export function App() {
  return (
    <div className="flex min-h-screen flex-col md:flex-row">
      <a href="#main" className="skip-link">
        {strings.skipToContent}
      </a>
      <nav
        aria-label={strings.navigationLabel}
        className="on-sidebar bg-sidebar p-4 text-sidebar-text md:w-56"
      >
        <img src="/brand/kavanii-logo-white.png" alt="Kavanii" width={120} height={40} className="mb-6" />
        <a
          href="#main"
          aria-current="page"
          className="block rounded-lg bg-sidebar-active px-3 py-2 font-medium text-sidebar-text"
        >
          {strings.overview}
        </a>
      </nav>
      <div className="flex min-w-0 flex-1 flex-col">
        <header className="flex flex-wrap items-center justify-between gap-3 border-b border-line bg-surface px-6 py-3">
          <p className="font-medium text-heading">{strings.productName}</p>
          <ThemeSelect />
        </header>
        <main id="main" tabIndex={-1} className="max-w-3xl p-6">
          <h1 className="mb-1 text-2xl">{strings.overview}</h1>
          <p className="mb-6 text-text-muted">{strings.overviewIntro}</p>
          <ApiStatus />
        </main>
      </div>
    </div>
  );
}
