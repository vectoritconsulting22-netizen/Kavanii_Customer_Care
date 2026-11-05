/** UI strings live here, not in components (NFR-15). */
export const strings = {
  productName: 'Kavanii Contact Centre',
  skipToContent: 'Skip to main content',
  navigationLabel: 'Main navigation',
  overview: 'Overview',
  overviewIntro:
    'The workspace is being set up. Queues, agents and conversations arrive in the next modules.',
  theme: {
    label: 'Theme',
    system: 'System',
    light: 'Light',
    dark: 'Dark',
  },
  apiStatus: {
    title: 'Platform status',
    label: 'API',
    loading: 'Checking',
    ok: 'Operational',
    error: 'Unavailable',
    errorHelp: 'The API could not be reached. Check that it is running, then try again.',
    retry: 'Try again',
  },
} as const;
