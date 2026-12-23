import { Suspense, useEffect, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Route, Routes } from 'react-router-dom';
import { ApiError } from './api/api';
import type { DevConfig } from './api/types';
import { qk, ScopeProvider, SessionProvider, useApi, useLookupsQuery, useMeQuery, useSessionActions } from './app/context';
import { SignInHelp } from './app/SignInHelp';
import { browser, currentPath, entraLoginUrl, isInsecurePage, isSignedOut, markSignedOut, readAccessCode, redirectedRecently, secureUrl, SessionNotKeptError, signInAsDemoUser, storeAccessCode, takeSignInNotice } from './app/signin';
import { errorMessage, isThrottled, NO_ACCESS_MESSAGE, SESSION_ENDED_MESSAGE, THROTTLED_MESSAGE } from './lib/errors';
import { lazyPage } from './lib/lazyPage';
import { Avatar, Button, Card, ErrorState, Field, Icon, RouteErrorBoundary, Skeleton, SkeletonRows, TextInput, useToast } from './components';
import { Home } from './pages/Home';
import { NotFound } from './pages/NotFound';
import { Register } from './pages/Register';
import { AppShell } from './shell/AppShell';
import { BrandMark, useBranding } from './shell/Brand';

// Split by route: Home and the register load with the shell, everything else on demand.
const Record = lazyPage(() => import('./pages/record/Record').then((m) => m.Record));
const NewContract = lazyPage(() => import('./pages/newcontract/NewContract').then((m) => m.NewContract));
const BatchUpload = lazyPage(() => import('./pages/newcontract/BatchUpload').then((m) => m.BatchUpload));
const Approvals = lazyPage(() => import('./pages/Approvals').then((m) => m.Approvals));
const Renewals = lazyPage(() => import('./pages/renewals/Renewals').then((m) => m.Renewals));
const Obligations = lazyPage(() => import('./pages/obligations/Obligations').then((m) => m.Obligations));
const Overview = lazyPage(() => import('./pages/overview/Overview').then((m) => m.Overview));
const Search = lazyPage(() => import('./pages/search/Search').then((m) => m.Search));
const PersonPage = lazyPage(() => import('./pages/search/People').then((m) => m.PersonPage));
const CounterpartyPage = lazyPage(() => import('./pages/search/People').then((m) => m.CounterpartyPage));
const CustomerByErp = lazyPage(() => import('./pages/search/CustomerByErp').then((m) => m.CustomerByErp));
const Preferences = lazyPage(() => import('./pages/Preferences').then((m) => m.Preferences));
const TeamCoverPage = lazyPage(() => import('./pages/TeamCoverPage').then((m) => m.TeamCoverPage));
const DataControl = lazyPage(() => import('./pages/DataControl').then((m) => m.DataControl));
const Settings = lazyPage(() => import('./pages/settings/Settings').then((m) => m.Settings));

function Splash() {
  return (
    <div className="center-page" role="status" aria-label="Loading DAFADocs">
      <div className="stack" style={{ gap: 14, alignItems: 'center' }}>
        <span className="brand__mark" aria-hidden="true">
          <Icon name="doc" size={18} />
        </span>
        <Skeleton width={160} height={12} />
      </div>
    </div>
  );
}

function SignInCard({ title, children }: { title: string; children: ReactNode }) {
  const branding = useBranding();
  return (
    <div className="center-page">
      <Card className="center-card">
        <div className="brand" style={{ padding: 0 }}>
          <BrandMark branding={branding} />
        </div>
        <h1 className="h2">{title}</h1>
        {children}
        <SignInHelp />
      </Card>
    </div>
  );
}

/** Entra mode: a 401 sends the browser to the API's sign-in endpoint and back to this page. */
function EntraSignIn() {
  const url = entraLoginUrl(currentPath());
  const [looping] = useState(() => redirectedRecently());
  const [signedOut] = useState(() => isSignedOut());
  useEffect(() => {
    if (!looping && !signedOut) browser.redirect(url);
  }, [looping, signedOut, url]);
  return (
    <SignInCard title={signedOut ? 'You are signed out' : looping ? 'Sign-in did not complete' : 'Signing you in'}>
      {signedOut ? (
        <>
          <p className="secondary">You have signed out of DAFADocs.</p>
          <a className="btn btn--block" href={url}>
            Sign in with your DAFA account
          </a>
        </>
      ) : looping ? (
        <>
          <p className="secondary">You were sent to sign in with your DAFA account, but the session was not started. Try again, or contact an administrator if it keeps happening.</p>
          <a className="btn btn--block" href={url}>
            Sign in with your DAFA account
          </a>
        </>
      ) : (
        <p className="secondary" role="status">
          Redirecting to sign in with your DAFA account. <a href={url}>Continue</a> if nothing happens.
        </p>
      )}
    </SignInCard>
  );
}

/** Test site with a shared access code: asked once per browser tab, before the demo-user picker. */
function AccessCodeForm({ notice, onAccepted }: { notice?: string; onAccepted: (code: string) => void }) {
  const api = useApi();
  const client = useQueryClient();
  const toast = useToast();
  const [code, setCode] = useState('');
  const [typedError, setError] = useState<string>();
  const [touched, setTouched] = useState(false);
  // The notice (a remembered code that stopped working) shows until the user starts typing.
  const error = typedError ?? (touched ? undefined : notice);
  const check = useMutation({
    mutationFn: (value: string) => api.getDevUsers(value),
    networkMode: 'always',
    onSuccess: (users, value) => {
      storeAccessCode(value);
      client.setQueryData(qk.devUsers, users);
      onAccepted(value);
    },
    onError: (e) => {
      if (isThrottled(e)) setError(THROTTLED_MESSAGE);
      else if (e instanceof ApiError && (e.status === 401 || e.status === 403)) setError('The access code is not correct');
      else toast.error(e);
    },
  });
  const submit = () => {
    const value = code.trim();
    if (!value) setError('Enter the access code');
    else check.mutate(value);
  };
  return (
    <SignInCard title="Enter the access code">
      <p className="secondary">This is a test environment with test data only. Enter the access code you were given to continue.</p>
      <form
        className="stack"
        style={{ gap: 14 }}
        noValidate
        onSubmit={(e) => {
          e.preventDefault();
          submit();
        }}
      >
        <Field label="Access code" error={error}>
          {(p) => (
            <TextInput
              {...p}
              type="password"
              autoComplete="off"
              autoFocus
              value={code}
              onChange={(e) => {
                setCode(e.target.value);
                setTouched(true);
                if (typedError) setError(undefined);
              }}
            />
          )}
        </Field>
        <Button type="submit" block loading={check.isPending}>
          Continue
        </Button>
      </form>
    </SignInCard>
  );
}

/**
 * The browser did not keep the session cookie: say so, and say what to do. On plain http the cause
 * is certain (the cookie is `Secure`), so the secure address is offered.
 */
function CookieNotKept() {
  const insecure = isInsecurePage();
  return (
    <div className="signin-error" role="alert">
      <strong>Your browser did not keep the sign-in cookie, so you are not signed in.</strong>{' '}
      {insecure ? (
        <>
          <span>This page is open on an address that is not secure (http). Sign-in only works on the secure address.</span>
          <a className="btn btn--block" href={secureUrl()}>
            Open the secure address (https)
          </a>
        </>
      ) : (
        <span>
          Allow cookies for this site and try again. On an iPad or iPhone: Settings &gt; Safari, switch off &quot;Block All Cookies&quot;. If it keeps happening, open &quot;Having trouble signing in?&quot; below and send us what it shows.
        </span>
      )}
    </div>
  );
}

/** Dev mode: pick a seeded demo user (after the access code, when the site requires one). */
function DevSignIn({ config }: { config: DevConfig }) {
  const api = useApi();
  const client = useQueryClient();
  const session = useSessionActions();
  const [code, setCode] = useState(() => readAccessCode());
  const [notice, setNotice] = useState<string>();
  // Why this screen is showing, when a 401 brought the user back here (app/queryClient.ts).
  const [arrival] = useState(() => takeSignInNotice());
  const needsCode = config.accessCodeRequired && !code;

  // `networkMode: 'always'`: a browser that wrongly reports "offline" must not park sign-in for ever.
  const users = useQuery({ queryKey: qk.devUsers, queryFn: () => api.getDevUsers(code), retry: false, enabled: !needsCode, networkMode: 'always' });
  const login = useMutation({
    // `dev/login`, then `me` with the new cookie: the app is shown only when the session really works.
    mutationFn: (userId: string) => signInAsDemoUser(api, userId, code),
    networkMode: 'always',
    onSuccess: (me) => {
      // Show the app right away and drop anything loaded while signed out.
      markSignedOut(false);
      session.signedIn(me);
    },
  });

  // A remembered code the server no longer accepts (on the list or at sign-in): forget it and ask again.
  const refused = (e: unknown) => e instanceof ApiError && (e.status === 401 || e.status === 403);
  const rejected = config.accessCodeRequired && !!code && (refused(users.error) || refused(login.error));
  useEffect(() => {
    if (!rejected) return;
    storeAccessCode(null);
    client.removeQueries({ queryKey: qk.devUsers });
    setNotice('The access code is no longer valid. Enter it again');
    setCode(undefined);
  }, [rejected, client]);

  if (needsCode || rejected) {
    return (
      <AccessCodeForm
        notice={notice}
        onAccepted={(value) => {
          setNotice(undefined);
          login.reset();
          setCode(value);
        }}
      />
    );
  }

  const cookieLost = login.error instanceof SessionNotKeptError || (!login.isPending && !login.isError && arrival === 'cookie-not-kept');
  return (
    <SignInCard title="Sign in">
      {users.isLoading ? (
        <SkeletonRows rows={4} label="Loading demo users" />
      ) : users.isError ? (
        <p className="secondary" role="alert">
          {isThrottled(users.error) ? THROTTLED_MESSAGE : 'Sign-in with a demo user is not available on this site. Reload the page to sign in with your DAFA account, or contact an administrator.'}
        </p>
      ) : (
        <>
          <p className="secondary">Test environment. Choose a demo user; each one has different access.</p>
          {cookieLost ? (
            <CookieNotKept />
          ) : login.isError ? (
            <div className="signin-error" role="alert">
              <strong>You could not be signed in.</strong>{' '}
              <span>{errorMessage(login.error, 'Something went wrong in the browser. Reload the page and try again.')}</span>
            </div>
          ) : arrival === 'session-ended' && !login.isPending ? (
            <p className="signin-error" role="status">
              {SESSION_ENDED_MESSAGE}
            </p>
          ) : null}
          <div className="user-list">
            {(users.data ?? []).map((u) => {
              const busy = login.isPending && login.variables === u.id;
              return (
                <button key={u.id} type="button" className="user-opt" disabled={login.isPending} aria-busy={busy || undefined} onClick={() => login.mutate(u.id)}>
                  <Avatar initials={u.initials} />
                  <span className="kv">
                    <span className="user-opt__name">{u.name}</span>
                    <span className="kv__k">{busy ? 'Signing in…' : u.title}</span>
                  </span>
                  {busy ? <span className="btn__spinner user-opt__spinner" aria-hidden="true" /> : null}
                </button>
              );
            })}
          </div>
        </>
      )}
    </SignInCard>
  );
}

/** Entra mode: the person is signed in with a DAFA account that has no (active) user in the app. */
function NoAccess({ onRetry }: { onRetry: () => void }) {
  return (
    <SignInCard title="No access">
      <p className="secondary" role="alert">
        {NO_ACCESS_MESSAGE}
      </p>
      <Button variant="secondary" block onClick={onRetry}>
        Try again
      </Button>
    </SignInCard>
  );
}

function StartError({ text, onRetry }: { text: string; onRetry: () => void }) {
  return (
    <div className="center-page">
      <Card className="center-card">
        <ErrorState title="DAFADocs could not start" text={text} onRetry={onRetry} />
      </Card>
    </div>
  );
}

export function App() {
  const api = useApi();
  // Anonymous, asked on start: decides between the demo-user picker and the Entra redirect.
  const config = useQuery({ queryKey: qk.devConfig, queryFn: () => api.getDevConfig(), retry: false, staleTime: Infinity, networkMode: 'always' });
  const me = useMeQuery();
  const lookups = useLookupsQuery(!!me.data);

  // The session cookie is `Secure`, so on plain http nobody can sign in: the browser drops it. A
  // site that says it needs https (`dev/config`) is moved there before anything else is shown.
  // It cannot loop: once on https this is never true again.
  const toHttps = config.data?.httpsRequired === true && isInsecurePage();
  useEffect(() => {
    if (toHttps) browser.replace(secureUrl());
  }, [toHttps]);

  if (toHttps) return <Splash />;
  if (me.isLoading) return <Splash />;
  if (me.isError || !me.data) {
    if (me.error instanceof ApiError && me.error.status === 401) {
      if (config.isLoading) return <Splash />;
      // An API without `dev/config` behaves as before: offer the demo-user picker.
      const mode: DevConfig = config.data ?? { authMode: 'Dev', accessCodeRequired: false };
      return mode.authMode === 'Entra' ? <EntraSignIn /> : <DevSignIn config={mode} />;
    }
    // Review finding M6: signed in, but the account is unknown to the app or deactivated.
    if (me.error instanceof ApiError && me.error.status === 403) {
      if (config.isLoading) return <Splash />;
      // Dev mode: the demo user was deactivated; another one can be chosen.
      if (config.data?.authMode !== 'Entra') return <DevSignIn config={config.data ?? { authMode: 'Dev', accessCodeRequired: false }} />;
      return <NoAccess onRetry={() => void me.refetch()} />;
    }
    return <StartError text="The server did not answer. Check your connection and try again." onRetry={() => void me.refetch()} />;
  }
  if (lookups.isError) return <StartError text="The reference data could not be loaded." onRetry={() => void lookups.refetch()} />;
  if (!lookups.data) return <Splash />;

  return (
    // Keyed on the user: switching demo user rebuilds the shell, navigation and every page.
    <SessionProvider key={me.data.id} me={me.data} lookups={lookups.data}>
      <ScopeProvider>
        <Suspense fallback={<Splash />}>
          <RouteErrorBoundary>
          <Routes>
            <Route path="/contracts/new" element={<NewContract />} />
            <Route path="/contracts/new/batch/:id" element={<BatchUpload />} />
            <Route element={<AppShell />}>
              <Route index element={<Home />} />
              <Route path="/contracts" element={<Register />} />
              <Route path="/contracts/:id" element={<Record />} />
              <Route path="/approvals" element={<Approvals />} />
              <Route path="/renewals" element={<Renewals />} />
              <Route path="/tasks" element={<Obligations />} />
              <Route path="/overview" element={<Overview />} />
              <Route path="/search" element={<Search />} />
              <Route path="/people/:id" element={<PersonPage />} />
              <Route path="/counterparties/:id" element={<CounterpartyPage />} />
              {/* Deep link from the CRM ("Open in DAFADocs"). */}
              <Route path="/customers/by-erp/:erpId" element={<CustomerByErp />} />
              <Route path="/preferences" element={<Preferences />} />
              <Route path="/team-cover" element={<TeamCoverPage />} />
              <Route path="/data-control" element={<DataControl />} />
              <Route path="/settings" element={<Settings />} />
              <Route path="/settings/:section" element={<Settings />} />
              <Route path="*" element={<NotFound />} />
            </Route>
          </Routes>
          </RouteErrorBoundary>
        </Suspense>
      </ScopeProvider>
    </SessionProvider>
  );
}
