import { Suspense, useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { apiMode } from '../api';
import { accessLabel, permissions, qk, useApi, useAppConfig, useLookups, useMe, useScope } from '../app/context';
import { Avatar, ButtonLink, Icon, RouteErrorBoundary, Select, Skeleton, type IconName } from '../components';
import { GlobalSearch } from './GlobalSearch';
import { NotificationBell } from './NotificationBell';
import { AssistantPanel } from './AssistantPanel';
import { UserSwitcher } from './UserSwitcher';
import { BrandMark, CompactLogo } from './Brand';
import { applyTheme } from '../lib/theme';
import { localStore, sessionStore } from '../lib/storage';

interface NavItem {
  to: string;
  label: string;
  icon: IconName;
  badge?: number;
  end?: boolean;
}

function useNavCounts() {
  const api = useApi();
  const home = useQuery({ queryKey: qk.home, queryFn: () => api.getHome() });
  return { tasks: home.data?.tasks.length ?? 0, approvals: home.data?.approvalsWaiting ?? 0, overdueObligations: home.data?.myObligations?.overdue ?? 0 };
}

const COLLAPSED_KEY = 'dafa.sidebar.collapsed';

/** The menu's expanded or collapsed state, remembered per user on this device. */
function useSidebarCollapsed(userId: string): [boolean, () => void] {
  const key = `${COLLAPSED_KEY}.${userId}`;
  const [collapsed, setCollapsed] = useState(() => localStore.get(key) === '1');
  useEffect(() => setCollapsed(localStore.get(key) === '1'), [key]);
  const toggle = () =>
    setCollapsed((was) => {
      localStore.set(key, was ? '0' : '1');
      return !was;
    });
  return [collapsed, toggle];
}

function Sidebar({ work, manage, onUser }: { work: NavItem[]; manage: NavItem[]; onUser: () => void }) {
  const me = useMe();
  const lookups = useLookups();
  const config = useAppConfig();
  const [collapsed, toggle] = useSidebarCollapsed(me.id);
  const appName = config.appName?.trim() || 'DAFADocs';
  const link = (item: NavItem) => (
    <NavLink key={item.to} to={item.to} end={item.end} className="nav-link" title={collapsed ? item.label : undefined} aria-label={collapsed ? item.label + (item.badge ? `, ${item.badge} open` : '') : undefined}>
      <Icon name={item.icon} />
      <span className="nav-label">{item.label}</span>
      {item.badge ? (
        <span className="nav-badge">
          {item.badge}
          <span className="sr-only"> open</span>
        </span>
      ) : null}
    </NavLink>
  );
  return (
    <nav className={`sidebar${collapsed ? ' sidebar--collapsed' : ''}`} aria-label="Main">
      <button
        type="button"
        className="sidebar__toggle"
        onClick={toggle}
        aria-expanded={!collapsed}
        aria-label={collapsed ? 'Expand menu' : 'Collapse menu'}
        title={collapsed ? 'Expand menu' : 'Collapse menu'}
      >
        <Icon name={collapsed ? 'chevronRight' : 'chevronLeft'} size={16} stroke={2.2} />
      </button>
      <Link to="/" className="brand" aria-label={`${appName}, home`}>
        <BrandMark branding={config.branding} appName={appName} />
      </Link>
      <span className="nav-group">Work</span>
      {work.map(link)}
      {manage.length > 0 ? <span className="nav-group">Manage</span> : null}
      {manage.map(link)}
      <div style={{ flex: '1 1 auto', minHeight: 24 }} />
      <button type="button" className="user-card" title={collapsed ? me.name : undefined} onClick={onUser} aria-haspopup="dialog" aria-label={`${me.name}, ${accessLabel(me, lookups)}. ${me.authMode === 'Dev' ? 'Switch demo user' : 'Account'}`}>
        <Avatar initials={me.initials} solid />
        <span className="stack" style={{ minWidth: 0 }}>
          <span className="user-card__name truncate">{me.name}</span>
          <span className="caption truncate">{accessLabel(me, lookups)}</span>
        </span>
        <span className="user-card__chev" aria-hidden="true">
          <Icon name="chevronDown" size={14} stroke={2.4} />
        </span>
      </button>
      {me.authMode === 'Dev' && !collapsed ? <span className="mode-note">{apiMode === 'mock' ? 'Dev mode · sample data in the browser' : 'Dev mode · test data'}</span> : null}
    </nav>
  );
}

/** Top-bar scope value while a link or saved view names several legal entities. */
const SEVERAL = '\u0000several';

function TopBar({ onUser }: { onUser: () => void }) {
  const me = useMe();
  const lookups = useLookups();
  const scope = useScope();
  const config = useAppConfig();
  return (
    <header className="topbar">
      {/* Phone: the sidebar with the logo is hidden, so the compact logo leads the header. */}
      <Link to="/" className="topbar__logo" aria-label={`${config.appName?.trim() || 'DAFADocs'}: My work`}>
        <CompactLogo branding={config.branding} />
      </Link>
      <GlobalSearch />
      <div className="spacer" />
      <Select
        className="scope-select"
        aria-label="Legal entity scope"
        value={scope.entityIds.length > 1 ? SEVERAL : scope.entityId}
        onChange={(e) => (e.target.value === SEVERAL ? undefined : scope.setEntityId(e.target.value))}
        placeholder="All entities"
        options={[...(scope.entityIds.length > 1 ? [{ value: SEVERAL, label: `${scope.entityIds.length} legal entities` }] : []), ...lookups.entities.map((e) => ({ value: e.id, label: e.name }))]}
      />
      <AssistantPanel />
      <NotificationBell />
      {/* Pages add their own actions here, beside "New contract" (the register's Export). */}
      <div id="topbar-actions" className="topbar__actions" />
      {permissions(me).canCreate ? (
        <ButtonLink to="/contracts/new" icon="plus" aria-label="New document">
          <span>New document</span>
        </ButtonLink>
      ) : null}
      <button type="button" className="topbar__avatar" onClick={onUser} aria-haspopup="dialog" aria-label={`${me.name}. ${me.authMode === 'Dev' ? 'Switch demo user' : 'Account'}`}>
        <Avatar initials={me.initials} solid size="lg" />
      </button>
    </header>
  );
}

function TabBar({ items }: { items: NavItem[] }) {
  return (
    <nav className="tabbar" aria-label="Main, phone">
      {items.map((item) => (
        <NavLink key={item.to} to={item.to} end={item.end} className="tabbar__link">
          <Icon name={item.icon} size={22} stroke={1.9} />
          {item.label}
          {item.badge ? (
            <span className="tabbar__badge">
              {item.badge}
              <span className="sr-only"> open</span>
            </span>
          ) : null}
        </NavLink>
      ))}
    </nav>
  );
}

const STARTED = 'dafa.started';

/**
 * Once per browser session: open the user's landing page (personal setting, else the role
 * default from General settings) and apply their default entity scope when the link has none.
 */
function useStartPreferences() {
  const config = useAppConfig();
  const me = useMe();
  const scope = useScope();
  const navigate = useNavigate();
  const location = useLocation();
  const done = useRef(false);
  useEffect(() => {
    if (done.current || !config.loaded) return;
    done.current = true;
    const started = sessionStore.get(STARTED) === '1';
    sessionStore.set(STARTED, '1');
    if (started) return;
    // The scope lives only in the URL, so the landing page navigation must carry it itself.
    // Order: the link's own scope, else the user's last scope on this device, else their default.
    const stored = readStoredScope(me.id);
    const entity = scope.entityIds.length > 0 ? null : stored !== null ? stored || null : config.defaultEntityId || null;
    if (location.pathname === '/' && config.landingPage !== 'home') navigate(`/${config.landingPage}${entity ? `?entity=${encodeURIComponent(entity)}` : location.search}`, { replace: true });
    else if (entity) scope.setEntityId(entity);
  }, [config.loaded, config.defaultEntityId, config.landingPage, scope, navigate, location.pathname, location.search, me.id]);

  // Remember the scope per user on this device (restored at the next session start).
  const current = scope.entityIds.length === 1 ? (scope.entityIds[0] ?? '') : '';
  useEffect(() => {
    if (!done.current) return;
    localStore.set(`${SCOPE_KEY}.${me.id}`, current);
  }, [current, me.id]);
}

const SCOPE_KEY = 'dafa.scope';
/** The user's last scope on this device: an id, '' (explicitly all entities) or null (never set). */
function readStoredScope(userId: string): string | null {
  return localStore.get(`${SCOPE_KEY}.${userId}`);
}

/** Item I: the signed-in user's theme from `me/preferences` (localStorage only bridges the first paint). */
function useUserTheme() {
  const api = useApi();
  const prefs = useQuery({ queryKey: qk.preferences, queryFn: () => api.getPreferences(), staleTime: 5 * 60_000, retry: false });
  const theme = prefs.data?.theme;
  useEffect(() => {
    if (theme) applyTheme(theme);
  }, [theme]);
}

/** Sidebar + top bar + routed page; the sidebar becomes a bottom tab bar under 720px. */
export function AppShell() {
  useUserTheme();
  const me = useMe();
  const perms = permissions(me);
  const counts = useNavCounts();
  const [switching, setSwitching] = useState(false);
  const location = useLocation();
  const mainRef = useRef<HTMLElement>(null);

  // Move focus to the page on navigation so keyboard and screen-reader users land on new content.
  const first = useRef(true);
  useEffect(() => {
    if (first.current) {
      first.current = false;
      return;
    }
    window.scrollTo(0, 0);
    mainRef.current?.focus({ preventScroll: true });
  }, [location.pathname]);

  useStartPreferences();

  const work: NavItem[] = [
    { to: '/', label: 'My work', icon: 'home', badge: counts.tasks, end: true },
    { to: '/contracts', label: 'Documents', icon: 'doc' },
    { to: '/renewals', label: 'Renewals', icon: 'calendar' },
    { to: '/approvals', label: 'Approvals', icon: 'check', badge: counts.approvals },
  ];
  // December 2026: the phone tab bar keeps its four tabs; on a phone the page opens from My work.
  const tasksItem: NavItem = { to: '/tasks', label: 'Tasks and obligations', icon: 'clock', badge: counts.overdueObligations };
  const tabs = work;
  const workNav: NavItem[] = [work[0]!, work[1]!, tasksItem, ...work.slice(2), { to: '/search', label: 'Search', icon: 'search' }];
  const manage: NavItem[] = [
    ...(perms.canSeeOverview ? [{ to: '/overview', label: 'Overview', icon: 'chart' as const }] : []),
    ...(me.canManageTeamCover ? [{ to: '/team-cover', label: 'Team cover', icon: 'users' as const }] : []),
    ...(perms.canControlData ? [{ to: '/data-control', label: 'Data control', icon: 'sliders' as const }] : []),
    ...(perms.canSeeSettings ? [{ to: '/settings', label: 'Settings', icon: 'gear' as const }] : []),
  ];

  return (
    <div className="shell">
      <a href="#main-content" className="skip-link" onClick={(e) => { e.preventDefault(); mainRef.current?.focus(); }}>
        Skip to content
      </a>
      <Sidebar work={workNav} manage={manage} onUser={() => setSwitching(true)} />
      <div className="main">
        <TopBar onUser={() => setSwitching(true)} />
        <main ref={mainRef} id="main-content" tabIndex={-1} style={{ outline: 'none' }}>
          <Suspense
            fallback={
              <div className="page" style={{ paddingTop: 10 }} role="status" aria-label="Loading page">
                <Skeleton width={220} height={30} />
                <Skeleton height={180} radius={18} />
              </div>
            }
          >
            <RouteErrorBoundary key={location.pathname}>
              <Outlet context={{ openUser: () => setSwitching(true) }} />
            </RouteErrorBoundary>
          </Suspense>
        </main>
      </div>
      <TabBar items={tabs} />
      {switching ? <UserSwitcher onClose={() => setSwitching(false)} /> : null}
    </div>
  );
}
