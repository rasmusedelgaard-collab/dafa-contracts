// E-mail HTML is shown in an iframe with an empty `sandbox` attribute (no scripts, no forms,
// no same-origin access) and a Content-Security-Policy that also blocks remote content, so a
// message is displayed exactly as stored but can never run or load anything.
export const EMAIL_CSP = "default-src 'none'; img-src data: cid:; style-src 'unsafe-inline'";
const META = `<meta http-equiv="Content-Security-Policy" content="${EMAIL_CSP}">`;

/** The `srcdoc` for the stored HTML: the CSP meta is put first in the head. */
export function emailSrcDoc(html: string): string {
  if (/<head[^>]*>/i.test(html)) return html.replace(/<head[^>]*>/i, (m) => `${m}${META}`);
  if (/<html[^>]*>/i.test(html)) return html.replace(/<html[^>]*>/i, (m) => `${m}<head>${META}</head>`);
  return `<!doctype html><html><head>${META}</head><body>${html}</body></html>`;
}
