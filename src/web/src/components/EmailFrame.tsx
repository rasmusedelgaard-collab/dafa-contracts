import { emailSrcDoc } from '../lib/emailFrame';

/**
 * Shows e-mail HTML exactly as stored, in an iframe that cannot run or load anything: an empty
 * `sandbox` attribute (no scripts, no forms, no same-origin access) plus a CSP in the document.
 */
export function EmailFrame({ html, title, tall }: { html: string; title: string; tall?: boolean }) {
  return <iframe className={`email-frame${tall ? ' email-frame--tall' : ''}`} title={title} sandbox="" referrerPolicy="no-referrer" loading="lazy" srcDoc={emailSrcDoc(html)} />;
}
