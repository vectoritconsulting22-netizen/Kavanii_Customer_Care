import { useEffect, useRef, useState } from 'react';
import { api, canSeeCustomers, errorMessage, isAdminLike, roleLabels, type Me } from '../api';
import { Home } from './Home';
import { BillingPage } from './Billing';
import { StaffPage } from './Staff';
import { AuditPage } from './Audit';
import { SupportPage } from './Support';
import { ChatsPage } from './Chats';
import { ChangePasswordForm } from './ChangePassword';
import { CustomersPage } from './Customers';
import { TrialsPage } from './Trials';
import { KnowledgePage } from './Knowledge';
import { TechnicalPage } from './Technical';
import { ContactCentrePage } from './ContactCentre';
import { MarketingPage } from './Marketing';
import { InsightsPage } from './Insights';

type PageId =
  | 'home'
  | 'customers'
  | 'trials'
  | 'billing'
  | 'support'
  | 'chats'
  | 'knowledge'
  | 'technical'
  | 'calls'
  | 'marketing'
  | 'insights'
  | 'staff'
  | 'audit'
  | 'password';

const pages: {
  id: PageId;
  label: string;
  adminOnly?: boolean;
  needsCustomers?: boolean;
  /** Hidden from Technical staff, who only use the technical workspace and the knowledge base. */
  notTechnical?: boolean;
  /** Shown only to these roles. */
  roles?: Me['role'][];
  inMenu?: false;
}[] = [
  { id: 'home', label: 'Home' },
  { id: 'customers', label: 'Customers', needsCustomers: true },
  { id: 'trials', label: 'Trials', roles: ['Admin', 'PlatformOwner', 'Billing', 'Support', 'Sales'] },
  {
    id: 'billing',
    label: 'Subscriptions & billing',
    roles: ['Admin', 'PlatformOwner', 'Billing', 'Support', 'Sales'],
  },
  { id: 'support', label: 'Support desk', notTechnical: true },
  { id: 'chats', label: 'Chats', notTechnical: true },
  { id: 'calls', label: 'Contact centre', roles: ['Support', 'Sales', 'Admin', 'PlatformOwner'] },
  { id: 'technical', label: 'Tech workspace', roles: ['Technical', 'Support', 'Admin', 'PlatformOwner'] },
  { id: 'marketing', label: 'Marketing', roles: ['Marketing', 'Sales', 'Admin', 'PlatformOwner'] },
  { id: 'insights', label: 'Ask & insights', roles: ['Admin', 'PlatformOwner', 'Billing', 'Sales', 'Support', 'Marketing'] },
  { id: 'knowledge', label: 'Knowledge base' },
  { id: 'staff', label: 'Staff', adminOnly: true },
  { id: 'audit', label: 'Audit log', adminOnly: true },
  // Reached from the person's own menu under their name, not the main list.
  { id: 'password', label: 'Change password', inMenu: false },
];

/** "#/billing/accounts/abc" is page "billing" with sub-path "accounts/abc". */
function routeFromHash(): { page: PageId; subPath: string } {
  const [id, ...rest] = window.location.hash.replace(/^#\/?/, '').split('/');
  return pages.some((p) => p.id === id)
    ? { page: id as PageId, subPath: rest.join('/') }
    : { page: 'home', subPath: '' };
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
  const [menuOpen, setMenuOpen] = useState(false);
  const [signOutError, setSignOutError] = useState<string | null>(null);
  const mainHeading = useRef<HTMLParagraphElement>(null);
  const isAdmin = isAdminLike(me);
  const seesCustomers = canSeeCustomers(me);

  useEffect(() => {
    const onHash = () => {
      setRoute(routeFromHash());
      setMenuOpen(false);
      setPasswordChanged(false);
      mainHeading.current?.focus();
    };
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  // Support and Admin staff check in every minute while the Back Office is open, so "available for chat" means someone
  // is really here. Away staff check in too; only Available ones count.
  const takesChats = me.role === 'Admin' || me.role === 'PlatformOwner' || me.role === 'Support';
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

  const visible = pages.filter(
    (p) =>
      p.inMenu !== false &&
      (!p.adminOnly || isAdmin) &&
      (!p.needsCustomers || seesCustomers) &&
      (!p.notTechnical || me.role !== 'Technical') &&
      (!p.roles || p.roles.includes(me.role)),
  );

  return (
    <div className="shell">
      <a className="skip-link" href="#main">
        Skip to content
      </a>
      <header className="topbar">
        <span className="brand">Kavanii Back Office</span>
        <button
          type="button"
          className="menu-button"
          aria-expanded={menuOpen}
          aria-controls="main-nav"
          onClick={() => setMenuOpen((o) => !o)}
        >
          {menuOpen ? 'Close menu' : 'Menu'}
        </button>
      </header>

      <nav id="main-nav" className={`sidebar${menuOpen ? ' open' : ''}`} aria-label="Main">
        <span className="brand sidebar-brand">Kavanii Back Office</span>
        <ul>
          {visible.map((p) => (
            <li key={p.id}>
              <a href={`#/${p.id}`} aria-current={p.id === page ? 'page' : undefined}>
                {p.label}
              </a>
            </li>
          ))}
        </ul>
        <div className="sidebar-foot">
          <p className="who">
            {me.name}
            <span className="muted"> · {roleLabels[me.role]}</span>
          </p>
          <a href="#/password" aria-current={page === 'password' ? 'page' : undefined}>
            Change password
          </a>
          <button type="button" className="secondary" onClick={signOut}>
            Sign out
          </button>
          {signOutError && (
            <p className="error" role="alert">
              {signOutError}
            </p>
          )}
        </div>
      </nav>

      <main
        id="main"
        className={`content${page === 'support' && route.subPath.startsWith('tickets/') ? ' wide' : ''}`}
      >
        {/* Where focus lands after moving to another page: visually hidden text, read out by screen readers. */}
        <p ref={mainHeading} tabIndex={-1} className="focus-target sr-only">
          {current.label}
        </p>
        {page === 'home' && <Home me={me} />}
        {page === 'customers' && <CustomersPage me={me} subPath={route.subPath} />}
        {page === 'trials' && <TrialsPage me={me} subPath={route.subPath} />}
        {page === 'billing' && <BillingPage me={me} subPath={route.subPath} />}
        {page === 'support' && <SupportPage me={me} subPath={route.subPath} />}
        {page === 'chats' && <ChatsPage me={me} subPath={route.subPath} />}
        {page === 'knowledge' && <KnowledgePage me={me} subPath={route.subPath} />}
        {page === 'technical' && <TechnicalPage me={me} subPath={route.subPath} />}
        {page === 'calls' && <ContactCentrePage me={me} subPath={route.subPath} />}
        {page === 'marketing' && <MarketingPage me={me} subPath={route.subPath} />}
        {page === 'insights' && <InsightsPage me={me} subPath={route.subPath} />}
        {page === 'staff' && (isAdmin ? <StaffPage me={me} /> : <AdminOnly title="Staff" />)}
        {page === 'audit' && (isAdmin ? <AuditPage /> : <AdminOnly title="Audit log" />)}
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
