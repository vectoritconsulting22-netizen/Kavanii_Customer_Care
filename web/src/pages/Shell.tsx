import { useEffect, useRef, useState } from 'react';
import { api, can, canEditPricing, canActOnSupport, errorMessage, P, roleLabels, type Me } from '../api';
import { Home } from './Home';
import { BillingPage } from './Billing';
import { StaffPage } from './Staff';
import { AuditPage } from './Audit';
import { SupportPage } from './Support';
import { ChatsPage } from './Chats';
import { WebsiteChatPage } from './WebsiteChat';
import { ChangePasswordForm } from './ChangePassword';
import { CustomersPage } from './Customers';
import { TrialsPage } from './Trials';
import { KnowledgePage } from './Knowledge';
import { TechnicalPage } from './Technical';
import { ContactCentrePage } from './ContactCentre';
import { MarketingPage } from './Marketing';
import { InsightsPage } from './Insights';
import { RevenuePage } from './Revenue';
import { RetentionPage } from './Retention';
import { SettingsPage } from './Settings';
import { ReferralsPage } from './Referrals';
import { marketingAreaHref, marketingAreaOf, marketingAreas, marketingTabLabel } from './marketingAreas';
import { canEditKnowledge } from './knowledgeApi';
import { Icon, type IconName } from './shellIcons';
import { GlobalSearch } from './shellSearch';
import { HelpPanel } from './HelpPanel';
import { TopMenu } from './shellMenu';
import { DeskNoticesProvider, NotificationBell } from './notifications';
import logoWhite from '../assets/kavanii-logo-white.png';
import './shell.css';

type PageId =
  | 'home'
  | 'customers'
  | 'trials'
  | 'billing'
  | 'revenue'
  | 'retention'
  | 'support'
  | 'chats'
  | 'website-chat'
  | 'knowledge'
  | 'technical'
  | 'calls'
  | 'marketing'
  | 'referrals'
  | 'insights'
  | 'staff'
  | 'audit'
  | 'settings'
  | 'password';

type GroupId = 'overview' | 'customers' | 'support' | 'growth' | 'admin';

const groups: { id: GroupId; label: string }[] = [
  { id: 'overview', label: 'Overview' },
  { id: 'customers', label: 'Customers' },
  { id: 'support', label: 'Support' },
  { id: 'growth', label: 'Growth' },
  { id: 'admin', label: 'Admin' },
];

const pages: {
  id: PageId;
  label: string;
  icon?: IconName;
  group?: GroupId;
  /** Shown only to people with any of these permissions. */
  perm?: string[];
  inMenu?: false;
}[] = [
  { id: 'home', label: 'Home', icon: 'home', group: 'overview' },
  { id: 'insights', label: 'Ask & insights', icon: 'insights', group: 'overview', perm: [P.insightsView] },
  { id: 'customers', label: 'Customers', icon: 'customers', group: 'customers', perm: [P.customersView] },
  { id: 'trials', label: 'Trials', icon: 'trials', group: 'customers', perm: [P.trialsView] },
  { id: 'billing', label: 'Subscriptions & billing', icon: 'billing', group: 'customers', perm: [P.billingView] },
  { id: 'revenue', label: 'Revenue analytics', icon: 'chart', group: 'customers', perm: [P.revenueView] },
  { id: 'retention', label: 'Retention', icon: 'people', group: 'customers', perm: [P.retentionView] },
  { id: 'support', label: 'Support desk', icon: 'support', group: 'support', perm: [P.ticketsView] },
  { id: 'chats', label: 'Chats', icon: 'chats', group: 'support', perm: [P.ticketsView] },
  { id: 'website-chat', label: 'Website chat', icon: 'chats', group: 'support', perm: [P.ticketsView] },
  { id: 'calls', label: 'Contact centre', icon: 'calls', group: 'support', perm: [P.calls] },
  { id: 'technical', label: 'Tech workspace', icon: 'technical', group: 'support', perm: [P.technical] },
  { id: 'knowledge', label: 'Knowledge base', icon: 'knowledge', group: 'support', perm: [P.knowledgePublished] },
  { id: 'marketing', label: 'Marketing', icon: 'marketing', group: 'growth', perm: [P.marketingView] },
  { id: 'referrals', label: 'Referrals', icon: 'gift', group: 'growth', perm: [P.referralsView] },
  { id: 'staff', label: 'Staff', icon: 'staff', group: 'admin', perm: [P.staffView, P.rolesView] },
  { id: 'audit', label: 'Audit log', icon: 'audit', group: 'admin', perm: [P.auditView] },
  { id: 'settings', label: 'Settings', icon: 'key', group: 'admin', perm: [P.marketingView] },
  // Reached from the person's own menu under their name, not the main list.
  { id: 'password', label: 'Change password', inMenu: false },
];

/** The menu someone with these permissions sees, grouped: used by the role preview on the Staff page. */
export function menuFor(permissions: string[]): { group: string; items: { label: string; icon?: IconName }[] }[] {
  const shown = pages.filter((p) => p.inMenu !== false && (!p.perm || p.perm.some((k) => permissions.includes(k))));
  return groups
    .map((g) => ({
      group: g.label,
      items: shown
        .filter((p) => p.group === g.id)
        .flatMap((p) =>
          p.id === 'marketing'
            ? marketingAreas.map((a) => ({ label: a.label, icon: a.icon as IconName | undefined }))
            : [{ label: p.label, icon: p.icon }],
        ),
    }))
    .filter((g) => g.items.length > 0);
}

/** Pages hidden from someone with these permissions. */
export function hiddenFor(permissions: string[]): string[] {
  return pages
    .filter((p) => p.inMenu !== false && p.perm && !p.perm.some((k) => permissions.includes(k)))
    .map((p) => p.label);
}

/** "#/billing/accounts/abc" is page "billing" with sub-path "accounts/abc". */
function routeFromHash(): { page: PageId; subPath: string } {
  const [id, ...rest] = window.location.hash.replace(/^#\/?/, '').split('/');
  // Settings used to be a Growth area: old links still open it.
  if (id === 'marketing' && rest[0] === 'settings') return { page: 'settings', subPath: '' };
  return pages.some((p) => p.id === id)
    ? { page: id as PageId, subPath: rest.join('/') }
    : { page: 'home', subPath: '' };
}

/** A sub-path segment as people read it: ids shortened, words capitalised. */
function crumbLabel(segment: string): string {
  let s = segment;
  try {
    s = decodeURIComponent(segment);
  } catch {
    // keep it as it is
  }
  if (/^[0-9a-f]{8}-[0-9a-f]{4}-/i.test(s) || (s.length >= 20 && /\d/.test(s) && !/\s/.test(s))) {
    return `${s.slice(0, 8)}…`;
  }
  if (s === 'roles') return 'Roles and Permissions';
  const words = s.replace(/[-_]+/g, ' ').trim();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

const storageKeys = { collapsed: 'bo.shell.collapsed', groups: 'bo.shell.closedGroups' };

function readStored<T>(key: string, fallback: T): T {
  try {
    const raw = window.localStorage.getItem(key);
    return raw === null ? fallback : (JSON.parse(raw) as T);
  } catch {
    return fallback;
  }
}

function writeStored(key: string, value: unknown) {
  try {
    window.localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Storage blocked or full: the setting just isn't remembered.
  }
}

const phoneQuery = '(max-width: 760px)';

function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  if (!parts.length) return '?';
  return (parts[0][0] + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}

export function Shell({
  me,
  onSignedOut,
  onMeChanged,
}: {
  me: Me;
  onSignedOut: () => void;
  onMeChanged: (me: Me) => void;
}) {
  const [passwordChanged, setPasswordChanged] = useState(false);
  const [route, setRoute] = useState(routeFromHash);
  const page = route.page;
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [collapsed, setCollapsed] = useState(() => readStored<boolean>(storageKeys.collapsed, false));
  const [closedGroups, setClosedGroups] = useState<GroupId[]>(() => readStored<GroupId[]>(storageKeys.groups, []));
  const [isPhone, setIsPhone] = useState(() => window.matchMedia(phoneQuery).matches);
  const [signOutError, setSignOutError] = useState<string | null>(null);
  const [helpOpen, setHelpOpen] = useState(false);

  // "?" opens Back Office Help anywhere, unless the person is typing somewhere.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== '?' || e.ctrlKey || e.metaKey || e.altKey) return;
      const t = e.target as HTMLElement | null;
      if (t && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName))) return;
      e.preventDefault();
      setHelpOpen((o) => !o);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);
  const mainHeading = useRef<HTMLParagraphElement>(null);
  const nav = useRef<HTMLElement>(null);
  const menuButton = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    const onHash = () => {
      setRoute(routeFromHash());
      setDrawerOpen(false);
      setPasswordChanged(false);
      mainHeading.current?.focus();
    };
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  useEffect(() => {
    const mq = window.matchMedia(phoneQuery);
    const onChange = () => {
      setIsPhone(mq.matches);
      if (!mq.matches) setDrawerOpen(false);
    };
    mq.addEventListener('change', onChange);
    return () => mq.removeEventListener('change', onChange);
  }, []);

  // The phone drawer: Escape closes it, and focus moves into it while it is open.
  useEffect(() => {
    if (!drawerOpen) return;
    nav.current?.querySelector<HTMLElement>('a, button')?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setDrawerOpen(false);
        menuButton.current?.focus();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [drawerOpen]);

  // Support and Admin staff check in every minute while the Back Office is open, so "available for chat" means someone
  // is really here. Away staff check in too; only Available ones count.
  const takesChats = can(me, P.ticketsEdit);
  useEffect(() => {
    if (!takesChats) return;
    // Also from a background tab: an agent with the desk open in another tab is still here.
    const checkIn = () => {
      api('/api/support/presence', { method: 'POST', body: {} }).catch(() => {});
    };
    checkIn();
    const timer = window.setInterval(checkIn, 60000);
    return () => window.clearInterval(timer);
  }, [takesChats]);

  const current = pages.find((p) => p.id === page)!;
  useEffect(() => {
    document.title = `${current.label} · Kavanii Back Office`;
  }, [current.label]);

  async function signOut() {
    setSignOutError(null);
    try {
      await api('/api/auth/sign-out', { method: 'POST', quiet401: true });
      onSignedOut();
    } catch (e) {
      setSignOutError(errorMessage(e));
    }
  }

  function toggleMenu() {
    if (isPhone) {
      setDrawerOpen((o) => !o);
    } else {
      setCollapsed((c) => {
        writeStored(storageKeys.collapsed, !c);
        return !c;
      });
    }
  }

  function toggleGroup(id: GroupId) {
    setClosedGroups((g) => {
      const next = g.includes(id) ? g.filter((x) => x !== id) : [...g, id];
      writeStored(storageKeys.groups, next);
      return next;
    });
  }

  const visible = pages.filter((p) => p.inMenu !== false && (!p.perm || can(me, ...p.perm)));
  const isVisible = (id: PageId) => visible.some((p) => p.id === id);

  const newItems: { href: string; label: string }[] = [
    isVisible('marketing') ? { href: '#/marketing/leads', label: 'New lead' } : null,
    canEditKnowledge(me) ? { href: '#/knowledge/new', label: 'New article' } : null,
    canActOnSupport(me) && isVisible('support') ? { href: '#/support/macros', label: 'New macro' } : null,
    canEditPricing(me) && isVisible('billing') ? { href: '#/billing/plans', label: 'Promotions' } : null,
  ].filter((x): x is { href: string; label: string } => x !== null);

  // Marketing reads "Marketing area / tab / ...", so the breadcrumb starts at the area, not one long Marketing page.
  const [firstSegment, ...otherSegments] = route.subPath.split('/').filter(Boolean);
  const area = page === 'marketing' ? marketingAreaOf(firstSegment) : null;
  const crumbRoot = area
    ? { label: area.label, href: marketingAreaHref(area) }
    : { label: current.label, href: `#/${page}` };
  const crumbs = area
    ? [marketingTabLabel(firstSegment) ?? area.tabs[0].label, ...otherSegments.map(crumbLabel)]
    : route.page === 'support' && /^q\//.test(route.subPath)
      ? ['Ticket quick view'] // #/support/q/<id>: the panel shows the ticket number itself
      : route.subPath.split('?')[0].split('/').filter(Boolean).map((s) => (page === 'referrals' && s === 'all' ? 'All referrals' : crumbLabel(s)));
  const firstName = me.name.trim().split(/\s+/)[0] || me.name;
  const wide = page === 'support' && route.subPath.startsWith('tickets/');

  return (
    <DeskNoticesProvider me={me}>
    <div className={`shell${collapsed && !isPhone ? ' collapsed' : ''}${drawerOpen ? ' drawer-open' : ''}`}>
      <a className="skip-link" href="#main">
        Skip to content
      </a>

      <nav id="main-nav" ref={nav} className="sidebar" aria-label="Main">
        <a className="sidebar-brand" href="#/home" aria-label="Kavanii Back Office, Home">
          <img className="sidebar-logo" src={logoWhite} alt="" />
          <span className="sidebar-mark" aria-hidden="true">
            K
          </span>
          <span className="sidebar-sub" aria-hidden="true">
            Back Office
          </span>
        </a>
        <div className="sidebar-groups">
          {groups.map((g) => {
            const items = visible.filter((p) => p.group === g.id);
            if (!items.length) return null;
            const open = (collapsed && !isPhone) || !closedGroups.includes(g.id);
            const listId = `nav-group-${g.id}`;
            return (
              <div className="nav-group" key={g.id}>
                <button
                  type="button"
                  className="nav-group-label"
                  aria-expanded={open}
                  aria-controls={listId}
                  onClick={() => toggleGroup(g.id)}
                >
                  <span>{g.label}</span>
                  <Icon name={open ? 'chevron-down' : 'chevron-right'} size={14} />
                </button>
                <ul id={listId} hidden={!open}>
                  {items.flatMap((p) =>
                    (p.id === 'marketing'
                      ? marketingAreas.map((a) => ({
                          key: `marketing-${a.id}`,
                          href: marketingAreaHref(a),
                          label: a.label,
                          icon: a.icon as IconName | undefined,
                          active: area?.id === a.id,
                        }))
                      : [{ key: p.id, href: `#/${p.id}`, label: p.label, icon: p.icon, active: p.id === page }]
                    ).map((item) => (
                      <li key={item.key}>
                        <a
                          href={item.href}
                          aria-current={item.active ? 'page' : undefined}
                          title={collapsed && !isPhone ? item.label : undefined}
                        >
                          {item.icon && <Icon name={item.icon} />}
                          <span className="nav-label">{item.label}</span>
                        </a>
                      </li>
                    )),
                  )}
                </ul>
              </div>
            );
          })}
        </div>
      </nav>
      {drawerOpen && <div className="shell-scrim" aria-hidden="true" onClick={() => setDrawerOpen(false)} />}

      <div className="shell-main">
        <header className="topbar">
          <button
            ref={menuButton}
            type="button"
            className="top-icon-button menu-button"
            aria-controls="main-nav"
            aria-expanded={isPhone ? drawerOpen : !collapsed}
            aria-label={
              isPhone
                ? drawerOpen
                  ? 'Close the menu'
                  : 'Open the menu'
                : collapsed
                  ? 'Expand the menu'
                  : 'Collapse the menu to icons'
            }
            title={isPhone ? 'Menu' : collapsed ? 'Expand the menu' : 'Collapse the menu'}
            onClick={toggleMenu}
          >
            <Icon name="menu" size={20} />
          </button>

          <nav className="breadcrumbs" aria-label="Breadcrumb">
            <ol>
              <li>
                {crumbs.length ? (
                  <a href={crumbRoot.href}>{crumbRoot.label}</a>
                ) : (
                  <span aria-current="page">{crumbRoot.label}</span>
                )}
              </li>
              {crumbs.map((c, i) => (
                <li key={i}>
                  <span aria-current={i === crumbs.length - 1 ? 'page' : undefined}>{c}</span>
                </li>
              ))}
            </ol>
          </nav>

          <div className="topbar-tools">
            <GlobalSearch me={me} />
            <NotificationBell />
            {newItems.length > 0 && (
              <TopMenu
                label="New"
                buttonContent={
                  <>
                    <Icon name="plus" size={16} />
                    <span className="top-button-text">New</span>
                  </>
                }
              >
                {(close) => (
                  <ul className="top-menu-list">
                    {newItems.map((n) => (
                      <li key={n.href}>
                        <a href={n.href} onClick={close}>
                          {n.label}
                        </a>
                      </li>
                    ))}
                  </ul>
                )}
              </TopMenu>
            )}
            <button
              type="button"
              className="top-button help"
              aria-label="Help: how to use the Back Office"
              aria-expanded={helpOpen}
              title="Help (?)"
              onClick={() => setHelpOpen((o) => !o)}
            >
              <Icon name="help" size={16} />
              <span className="top-button-text">Help</span>
            </button>
            <HelpPanel open={helpOpen} onClose={() => setHelpOpen(false)} />
            <TopMenu
              label={`Your account: ${me.name}, ${me.roleName || roleLabels[me.role]}`}
              buttonClass="top-user"
              buttonContent={
                <>
                  <span className="avatar" aria-hidden="true">
                    {initials(me.name)}
                  </span>
                  <span className="top-user-name">Hi, {firstName}</span>
                  <Icon name="chevron-down" size={14} />
                </>
              }
            >
              {(close) => (
                <>
                  <div className="top-menu-head">
                    <strong>{me.name}</strong>
                    <span className="muted small">{me.email}</span>
                    <span className="badge neutral">{me.roleName || roleLabels[me.role]}</span>
                  </div>
                  <ul className="top-menu-list">
                    <li>
                      <a href="#/password" onClick={close} aria-current={page === 'password' ? 'page' : undefined}>
                        <Icon name="key" size={16} /> Change password
                      </a>
                    </li>
                    <li>
                      <button type="button" onClick={signOut}>
                        <Icon name="sign-out" size={16} /> Sign out
                      </button>
                    </li>
                  </ul>
                </>
              )}
            </TopMenu>
          </div>
        </header>
        {signOutError && (
          <p className="error shell-alert" role="alert">
            Couldn't sign out: {signOutError}
          </p>
        )}

        <main id="main" className={`content${wide ? ' wide' : ''}`}>
          {/* Where focus lands after moving to another page: visually hidden text, read out by screen readers. */}
          <p ref={mainHeading} tabIndex={-1} className="focus-target sr-only">
            {current.label}
          </p>
          {page === 'home' && <Home me={me} />}
          {page === 'customers' && <CustomersPage me={me} subPath={route.subPath} />}
          {page === 'trials' && <TrialsPage me={me} subPath={route.subPath} />}
          {page === 'billing' && <BillingPage me={me} subPath={route.subPath} />}
          {page === 'revenue' && <RevenuePage me={me} />}
          {page === 'retention' && <RetentionPage me={me} />}
          {page === 'support' && <SupportPage me={me} subPath={route.subPath} />}
          {page === 'chats' && <ChatsPage me={me} subPath={route.subPath} />}
          {page === 'website-chat' && <WebsiteChatPage me={me} />}
          {page === 'knowledge' && <KnowledgePage me={me} subPath={route.subPath} />}
          {page === 'technical' && <TechnicalPage me={me} subPath={route.subPath} />}
          {page === 'calls' && <ContactCentrePage me={me} subPath={route.subPath} />}
          {page === 'marketing' && <MarketingPage me={me} subPath={route.subPath} />}
          {page === 'referrals' && <ReferralsPage me={me} subPath={route.subPath} />}
          {page === 'insights' && <InsightsPage me={me} subPath={route.subPath} />}
          {page === 'staff' &&
            (can(me, P.staffView, P.rolesView) ? (
              <StaffPage me={me} subPath={route.subPath} />
            ) : (
              <AdminOnly title="Staff" />
            ))}
          {page === 'settings' && <SettingsPage me={me} subPath={route.subPath} />}
          {page === 'audit' && (can(me, P.auditView) ? <AuditPage /> : <AdminOnly title="Audit log" />)}
          {page === 'password' &&
            (passwordChanged ? (
              <>
                <h1>Change your password</h1>
                <p className="notice" role="status">
                  Your password has been changed. You've been signed out of the Back Office everywhere else.
                </p>
                <p>
                  <a href="#/home">Back to Home</a>
                </p>
              </>
            ) : (
              <section className="card">
                <ChangePasswordForm
                  required={false}
                  onChanged={(updated) => {
                    setPasswordChanged(true);
                    onMeChanged(updated);
                  }}
                  onCancel={() => {
                    window.location.hash = '#/home';
                  }}
                />
              </section>
            ))}
        </main>
      </div>
    </div>
    </DeskNoticesProvider>
  );
}

function AdminOnly({ title }: { title: string }) {
  return (
    <>
      <h1>{title}</h1>
      <p>Only Admins can see this page.</p>
    </>
  );
}
