// A small line-icon set for the app frame: 24px grid, 1.5px stroke, drawn at 18px. Decorative: the label beside each
// icon (or the button's aria-label) says what it is.

import type { ReactNode } from 'react';

export type IconName =
  | 'home'
  | 'insights'
  | 'customers'
  | 'trials'
  | 'billing'
  | 'support'
  | 'chats'
  | 'calls'
  | 'technical'
  | 'knowledge'
  | 'marketing'
  | 'staff'
  | 'audit'
  | 'menu'
  | 'search'
  | 'plus'
  | 'help'
  | 'chevron-down'
  | 'chevron-right'
  | 'close'
  | 'key'
  | 'sign-out'
  | 'ticket'
  | 'people'
  | 'shield'
  | 'history'
  | 'eye'
  | 'compare'
  | 'check'
  | 'lock'
  | 'pencil'
  | 'trash'
  | 'reset'
  | 'admin'
  | 'funnel'
  | 'campaign'
  | 'send'
  | 'globe'
  | 'chart'
  | 'bell'
  | 'mail'
  | 'phone'
  | 'flag'
  | 'warning'
  | 'clock'
  | 'assign-me'
  | 'sound'
  | 'sound-off'
  | 'window'
  | 'junk'
  | 'restore'
  | 'gift';

const paths: Record<IconName, ReactNode> = {
  bell: (
    <>
      <path d="M6.5 16.5V11a5.5 5.5 0 0 1 11 0v5.5l1.5 1.5h-14z" />
      <path d="M10 20.5h4" />
    </>
  ),
  mail: (
    <>
      <rect x="3.5" y="5.5" width="17" height="13" rx="2" />
      <path d="M4.5 7l7.5 5.5L19.5 7" />
    </>
  ),
  phone: (
    <path d="M6.5 3.5h3l1.5 4.5-2 1.5a10 10 0 0 0 5.5 5.5l1.5-2 4.5 1.5v3a2 2 0 0 1-2 2A15 15 0 0 1 4.5 5.5a2 2 0 0 1 2-2z" />
  ),
  flag: (
    <>
      <path d="M6 21V4" />
      <path d="M6 4.5h11l-2.5 4 2.5 4H6" fill="currentColor" />
    </>
  ),
  warning: (
    <>
      <path d="M12 4l9 15.5H3z" />
      <path d="M12 10v4M12 16.8v.2" />
    </>
  ),
  clock: (
    <>
      <circle cx="12" cy="12" r="8.5" />
      <path d="M12 7.5V12l3 2" />
    </>
  ),
  'assign-me': (
    <>
      <circle cx="10" cy="8" r="3.5" />
      <path d="M3.5 19.5c.6-3.6 3.2-5.5 6.5-5.5M14.5 17l2 2 4-4" />
    </>
  ),
  sound: (
    <>
      <path d="M4.5 9.5h3l4.5-4v13l-4.5-4h-3z" />
      <path d="M15.5 9a4 4 0 0 1 0 6M18 6.5a7.5 7.5 0 0 1 0 11" />
    </>
  ),
  'sound-off': (
    <>
      <path d="M4.5 9.5h3l4.5-4v13l-4.5-4h-3z" />
      <path d="M16 9.5l5 5M21 9.5l-5 5" />
    </>
  ),
  gift: (
    <>
      <rect x="4" y="9" width="16" height="11" rx="1.5" />
      <path d="M3.5 9h17M12 9v11" />
      <path d="M12 9c-1.5-3.5-5.5-4-5.5-1.5S10 9 12 9zM12 9c1.5-3.5 5.5-4 5.5-1.5S14 9 12 9z" />
    </>
  ),
  junk: (
    <>
      <circle cx="12" cy="12" r="8.5" />
      <path d="M6 6l12 12" />
    </>
  ),
  restore: (
    <>
      <path d="M4.5 9.5h10a5 5 0 0 1 0 10H9" />
      <path d="M8 6 4.5 9.5 8 13" />
    </>
  ),
  window: (
    <>
      <rect x="3.5" y="4.5" width="17" height="15" rx="2" />
      <path d="M3.5 8.5h17M6.5 6.5h.01M9 6.5h.01" />
    </>
  ),
  people: (
    <>
      <circle cx="9" cy="8.5" r="3.2" />
      <path d="M3.5 19c0-3.2 2.5-5.2 5.5-5.2s5.5 2 5.5 5.2" />
      <path d="M15.5 5.6a3 3 0 0 1 0 5.8M17.5 14.2c1.9.6 3 2.3 3 4.8" />
    </>
  ),
  shield: (
    <>
      <path d="M12 3.5l7 2.6v5.4c0 4.3-2.9 7.6-7 9-4.1-1.4-7-4.7-7-9V6.1z" />
      <path d="M9 12l2.2 2.2L15.2 10" />
    </>
  ),
  history: (
    <>
      <path d="M4.5 12a7.5 7.5 0 1 0 2.2-5.3L4.5 9" />
      <path d="M4.5 4.5V9H9M12 8v4.3l2.8 1.7" />
    </>
  ),
  eye: (
    <>
      <path d="M2.8 12S6.2 5.8 12 5.8 21.2 12 21.2 12 17.8 18.2 12 18.2 2.8 12 2.8 12z" />
      <circle cx="12" cy="12" r="2.8" />
    </>
  ),
  compare: <path d="M7 4.5L3.5 8 7 11.5M3.5 8h13M17 12.5l3.5 3.5-3.5 3.5M20.5 16h-13" />,
  check: <path d="M5 12.5l4.3 4.3L19 7.2" />,
  lock: (
    <>
      <rect x="5" y="10.5" width="14" height="9.5" rx="2" />
      <path d="M8 10.5V8a4 4 0 0 1 8 0v2.5" />
    </>
  ),
  pencil: <path d="M14.8 5.2l4 4L9 19H5v-4zM12.8 7.2l4 4" />,
  trash: <path d="M4.5 7h15M9.5 7V4.5h5V7M6.5 7l1 13h9l1-13M10 11v5.5M14 11v5.5" />,
  reset: (
    <>
      <path d="M19.5 12a7.5 7.5 0 1 1-2.2-5.3L19.5 9" />
      <path d="M19.5 4.5V9H15" />
    </>
  ),
  admin: (
    <>
      <circle cx="12" cy="12" r="3" />
      <path d="M12 3v2.5M12 18.5V21M3 12h2.5M18.5 12H21M5.6 5.6l1.8 1.8M16.6 16.6l1.8 1.8M18.4 5.6l-1.8 1.8M7.4 16.6l-1.8 1.8" />
    </>
  ),
  home: (
    <>
      <path d="M3.5 10.5 12 4l8.5 6.5" />
      <path d="M5.5 9v10.5h5v-6h3v6h5V9" />
    </>
  ),
  insights: (
    <>
      <path d="M12 3.5l1.8 4.7 4.7 1.8-4.7 1.8L12 16.5l-1.8-4.7L5.5 10l4.7-1.8z" />
      <path d="M18.5 15.5l.8 2 2 .8-2 .8-.8 2-.8-2-2-.8 2-.8z" />
    </>
  ),
  customers: (
    <>
      <circle cx="9" cy="8.5" r="3.5" />
      <path d="M2.5 19.5c.6-3.4 3.2-5.5 6.5-5.5s5.9 2.1 6.5 5.5" />
      <path d="M15.5 5.2a3.5 3.5 0 0 1 0 6.6" />
      <path d="M18 14.4c1.9.8 3.1 2.6 3.5 5.1" />
    </>
  ),
  trials: (
    <>
      <path d="M7 3.5h10M7 20.5h10" />
      <path d="M8 3.5v3.2c0 1.6 4 3.8 4 5.3s-4 3.7-4 5.3v3.2M16 3.5v3.2c0 1.6-4 3.8-4 5.3s4 3.7 4 5.3v3.2" />
    </>
  ),
  billing: (
    <>
      <rect x="3" y="5.5" width="18" height="13" rx="2" />
      <path d="M3 9.5h18M7 15h4" />
    </>
  ),
  support: (
    <>
      <circle cx="12" cy="12" r="8.5" />
      <circle cx="12" cy="12" r="3.5" />
      <path d="M6 6l3.5 3.5M18 6l-3.5 3.5M6 18l3.5-3.5M18 18l-3.5-3.5" />
    </>
  ),
  chats: (
    <>
      <path d="M4 5.5h16v10H9.5L5 19.5v-4H4z" />
      <path d="M8 9.5h8M8 12.5h5" />
    </>
  ),
  calls: (
    <path d="M6.5 3.5h3l1.5 4-2 1.3a10 10 0 0 0 6.2 6.2l1.3-2 4 1.5v3a2 2 0 0 1-2 2A15.5 15.5 0 0 1 4.5 5.5a2 2 0 0 1 2-2z" />
  ),
  technical: (
    <>
      <path d="M8.5 8 4.5 12l4 4M15.5 8l4 4-4 4M13.5 5.5l-3 13" />
    </>
  ),
  knowledge: (
    <>
      <path d="M4.5 5c2.8-1 5.3-.8 7.5.8v13.7c-2.2-1.6-4.7-1.8-7.5-.8z" />
      <path d="M19.5 5c-2.8-1-5.3-.8-7.5.8v13.7c2.2-1.6 4.7-1.8 7.5-.8z" />
    </>
  ),
  marketing: (
    <>
      <path d="M4 10v4h3l7 4.5v-13L7 10z" />
      <path d="M7 14l1.2 5h2.3L9.6 14.6M17.5 9.5a3.5 3.5 0 0 1 0 5" />
    </>
  ),
  funnel: <path d="M4 5h16l-6 7.5V19l-4-2v-4.5z" />,
  campaign: (
    <>
      <rect x="4" y="4.5" width="16" height="15" rx="2" />
      <path d="M4 9h16M8.5 13h7M8.5 16h4" />
    </>
  ),
  send: <path d="M20 4 3.5 10.5l6.5 2.5 2.5 6.5zM10 13l4-4" />,
  globe: (
    <>
      <circle cx="12" cy="12" r="8" />
      <path d="M4 12h16M12 4c2.2 2.2 3.3 4.9 3.3 8s-1.1 5.8-3.3 8c-2.2-2.2-3.3-4.9-3.3-8S9.8 6.2 12 4z" />
    </>
  ),
  chart: <path d="M4.5 19.5h15M7 16v-4M11 16V8M15 16v-6M19 16V5" />,
  staff: (
    <>
      <rect x="4" y="3.5" width="16" height="17" rx="2" />
      <circle cx="12" cy="10" r="2.8" />
      <path d="M7.5 17c.7-2 2.4-3.2 4.5-3.2s3.8 1.2 4.5 3.2" />
    </>
  ),
  audit: (
    <>
      <rect x="5" y="4.5" width="14" height="16" rx="2" />
      <path d="M9 3.5h6v2.5H9zM8.5 11h7M8.5 14.5h7M8.5 18h4" />
    </>
  ),
  menu: <path d="M4 6.5h16M4 12h16M4 17.5h16" />,
  search: (
    <>
      <circle cx="10.5" cy="10.5" r="6" />
      <path d="M15 15l5 5" />
    </>
  ),
  plus: <path d="M12 5v14M5 12h14" />,
  help: (
    <>
      <circle cx="12" cy="12" r="8.5" />
      <path d="M9.6 9.5a2.5 2.5 0 0 1 4.9.6c0 1.7-2.5 2.1-2.5 3.6" />
      <path d="M12 16.6v.4" />
    </>
  ),
  'chevron-down': <path d="M6.5 9.5 12 15l5.5-5.5" />,
  'chevron-right': <path d="M9.5 6.5 15 12l-5.5 5.5" />,
  close: <path d="M6.5 6.5l11 11M17.5 6.5l-11 11" />,
  key: (
    <>
      <circle cx="8" cy="15" r="4" />
      <path d="M11 12l8.5-8.5M16.5 6.5l2.5 2.5M14 9l2 2" />
    </>
  ),
  'sign-out': (
    <>
      <path d="M14 4.5H6.5a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2H14" />
      <path d="M10 12h10M16.5 8.5 20 12l-3.5 3.5" />
    </>
  ),
  ticket: (
    <>
      <path d="M3.5 7.5a1 1 0 0 1 1-1h15a1 1 0 0 1 1 1v2.5a2 2 0 0 0 0 4v2.5a1 1 0 0 1-1 1h-15a1 1 0 0 1-1-1V14a2 2 0 0 0 0-4z" />
      <path d="M14.5 6.5v11" strokeDasharray="2 2" />
    </>
  ),
};

export function Icon({ name, size = 18 }: { name: IconName; size?: number }) {
  return (
    <svg
      className="icon"
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={1.5}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      {paths[name]}
    </svg>
  );
}
