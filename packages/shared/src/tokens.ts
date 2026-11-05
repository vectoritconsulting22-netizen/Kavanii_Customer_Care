/** Design tokens. See docs/design/theme.md for sources and rules. Components use these, never hex values. */
export interface TokenPair {
  readonly light: string;
  readonly dark: string;
}

const same = (value: string): TokenPair => ({ light: value, dark: value });

export const colorTokens = {
  page: { light: '#F6F6FB', dark: '#10122E' },
  surface: { light: '#FFFFFF', dark: '#171A3F' },
  heading: { light: '#191E57', dark: '#EEF0FF' },
  text: { light: '#2E3260', dark: '#D5D7EE' },
  'text-muted': { light: '#5E5B70', dark: '#A3A6C9' },
  line: { light: '#E3E4EF', dark: '#2B2F66' },
  'control-border': { light: '#8488A6', dark: '#6C70A8' },
  primary: { light: '#191E57', dark: '#8F96F0' },
  'primary-hover': { light: '#12164A', dark: '#A9AEF5' },
  'on-primary': { light: '#FFFFFF', dark: '#10122E' },
  'primary-subtle': { light: '#F1EDFA', dark: '#252A6E' },
  accent: same('#C94A00'),
  'accent-hover': same('#A83E00'),
  'on-accent': same('#FFFFFF'),
  'accent-text': { light: '#B34200', dark: '#FF9A5C' },
  'brand-orange': same('#FF6400'),
  lavender: same('#A18BD6'),
  focus: { light: '#2B6CEB', dark: '#6C9BF5' },
  sidebar: { light: '#191E57', dark: '#0C0E26' },
  'sidebar-text': same('#D5D7EE'),
  'sidebar-active': { light: '#2B3180', dark: '#252A6E' },
  success: { light: '#1F7A3E', dark: '#6FDD97' },
  'success-bg': { light: '#ECFDF3', dark: '#123524' },
  warning: { light: '#B34200', dark: '#F2C35B' },
  'warning-bg': { light: '#FFF0E6', dark: '#3A2C08' },
  danger: { light: '#B42318', dark: '#FF9C92' },
  'danger-bg': { light: '#FEF3F2', dark: '#40170F' },
  info: { light: '#2B3A8F', dark: '#AEB6F5' },
  'info-bg': { light: '#E7E8F5', dark: '#20245C' },
} as const satisfies Record<string, TokenPair>;

export type ColorToken = keyof typeof colorTokens;

export const shapeTokens = {
  'radius-control': '8px',
  'radius-card': '12px',
  'radius-pill': '999px',
  'shadow-card': '0 2px 8px rgba(25, 30, 87, .06)',
  'shadow-overlay': '0 12px 40px rgba(25, 30, 87, .09)',
  'font-sans': '"Poppins", system-ui, -apple-system, "Segoe UI", Roboto, Arial, sans-serif',
} as const;
