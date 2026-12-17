/* eslint-disable react-refresh/only-export-components */
import { useQuery } from '@tanstack/react-query';
import { useApi } from '../app/context';
import type { Branding } from '../api/types';
import { Icon } from '../components';

/**
 * The logo at the top of the menu and on the sign-in screen (owner item F), with the app name
 * underneath (General settings; DAFADocs by default). An uploaded logo is shown as an <img> (never
 * inlined, so an SVG cannot run anything), on a transparent background with no tile behind it,
 * max 40 px high, aspect ratio kept. A dark-theme logo is used in the dark theme when there is
 * one (item I); otherwise the normal one. The collapsed menu shows only the compact logo or mark.
 */
export function BrandMark({ branding, appName = 'DAFADocs' }: { branding?: Branding | null; appName?: string }) {
  const api = useApi();
  const logo = branding?.logoUrl ? api.assetUrl(branding.logoUrl) : null;
  const dark = branding?.darkLogoUrl ? api.assetUrl(branding.darkLogoUrl) : logo;
  const compact = branding?.compactLogoUrl ? api.assetUrl(branding.compactLogoUrl) : null;
  return (
    <span className="brand__stack">
      {logo ? (
        <>
          <img className="brand__logo brand__logo--light" src={logo} alt={appName} />
          <img className="brand__logo brand__logo--dark" src={dark ?? logo} alt="" aria-hidden="true" />
          {compact ? <img className="brand__logo brand__logo--compact" src={compact} alt="" aria-hidden="true" /> : null}
        </>
      ) : (
        <span className="brand__mark" aria-hidden="true">
          <Icon name="doc" size={18} />
        </span>
      )}
      <span className="brand__name">{appName}</span>
    </span>
  );
}

/** Branding for screens outside the session (sign-in): anonymous `GET branding`. */
export function useBranding(): Branding | null {
  const api = useApi();
  const q = useQuery({ queryKey: ['branding'], queryFn: () => api.getBranding(), retry: false, staleTime: 5 * 60_000 });
  return q.data ?? null;
}

/**
 * The compact logo for the phone header (carried over from release 4): the uploaded compact icon,
 * else the default mark. Shown as an <img>, 32 px, never inlined.
 */
export function CompactLogo({ branding }: { branding?: Branding | null }) {
  const api = useApi();
  const compact = branding?.compactLogoUrl ? api.assetUrl(branding.compactLogoUrl) : null;
  if (compact) return <img className="compact-logo" src={compact} alt="" />;
  return (
    <span className="brand__mark compact-logo compact-logo--mark" aria-hidden="true">
      <Icon name="doc" size={16} />
    </span>
  );
}
