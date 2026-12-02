// The branded HTML layout of notification e-mails, as the mock "sends" them
// (docs/CONTRACT_V5.md §6.1): table layout, inline CSS, no scripts and no external resources.
const esc = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

export interface EmailParts {
  appName: string;
  /** `data:` URI of the logo, or null for the text mark. */
  logo: string | null;
  subject: string;
  /** Plain text; blank line = new paragraph. */
  body: string;
  recipientName: string;
  contractUrl: string | null;
  facts: [string, string][];
  reason: string;
  settingsUrl: string;
}

function paragraphs(body: string): string {
  const linked = (text: string) =>
    esc(text).replace(/https?:\/\/[^\s<]+/g, (url) => `<a href="${url}" style="color:#1f6391;text-decoration:underline;">${url}</a>`);
  return body
    .trim()
    .split(/\n{2,}/)
    .map((p) => `<p style="margin:0 0 14px;font-size:15px;line-height:1.55;color:#1c2733;">${linked(p).replace(/\n/g, '<br>')}</p>`)
    .join('');
}

export function renderEmailHtml(p: EmailParts): string {
  const brand = p.logo
    ? `<img src="${p.logo}" alt="${esc(p.appName)}" height="28" style="display:block;height:28px;border:0;">`
    : `<span style="font-size:17px;font-weight:700;color:#ffffff;letter-spacing:-0.01em;">${esc(p.appName)}</span>`;
  const facts = p.facts.length
    ? `<table role="presentation" cellpadding="0" cellspacing="0" width="100%" style="margin:6px 0 18px;border-collapse:collapse;border:1px solid #dfe5ec;border-radius:8px;">${p.facts
        .map(([k, v], i) => `<tr><td style="padding:9px 14px;font-size:13px;color:#5b6772;width:38%;${i ? 'border-top:1px solid #dfe5ec;' : ''}">${esc(k)}</td><td style="padding:9px 14px;font-size:13px;font-weight:600;color:#1c2733;${i ? 'border-top:1px solid #dfe5ec;' : ''}">${esc(v)}</td></tr>`)
        .join('')}</table>`
    : '';
  const button = p.contractUrl
    ? `<table role="presentation" cellpadding="0" cellspacing="0" style="margin:4px 0 6px;"><tr><td style="background:#1f6391;border-radius:8px;"><a href="${esc(p.contractUrl)}" style="display:inline-block;padding:11px 20px;font-size:14px;font-weight:600;color:#ffffff;text-decoration:none;">Open in ${esc(p.appName)}</a></td></tr></table>`
    : '';
  return `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="color-scheme" content="light">
<title>${esc(p.subject)}</title>
</head>
<body style="margin:0;padding:0;background:#eef2f6;font-family:'Segoe UI',Arial,Helvetica,sans-serif;">
<table role="presentation" cellpadding="0" cellspacing="0" width="100%" style="background:#eef2f6;">
<tr><td align="center" style="padding:24px 12px;">
<table role="presentation" cellpadding="0" cellspacing="0" width="600" style="width:100%;max-width:600px;background:#ffffff;border-radius:12px;overflow:hidden;border:1px solid #dfe5ec;">
<tr><td style="background:#0d3a5a;padding:18px 28px;">${brand}</td></tr>
<tr><td style="padding:28px 28px 8px;">
<h1 style="margin:0 0 16px;font-size:20px;line-height:1.3;font-weight:700;color:#0f1c28;">${esc(p.subject)}</h1>
${paragraphs(p.body)}
${facts}
${button}
</td></tr>
<tr><td style="padding:18px 28px 24px;border-top:1px solid #dfe5ec;">
<p style="margin:0;font-size:12px;line-height:1.5;color:#66717d;">${esc(p.reason)} <a href="${esc(p.settingsUrl)}" style="color:#1f6391;">Change your notification settings</a>.</p>
</td></tr>
</table>
</td></tr>
</table>
</body>
</html>`;
}

export function renderEmailText(p: Pick<EmailParts, 'subject' | 'body' | 'contractUrl' | 'facts' | 'reason' | 'appName'>): string {
  return [
    p.subject,
    '',
    p.body.trim(),
    ...(p.facts.length ? ['', ...p.facts.map(([k, v]) => `${k}: ${v}`)] : []),
    ...(p.contractUrl ? ['', `Open in ${p.appName}: ${p.contractUrl}`] : []),
    '',
    '--',
    p.reason,
  ].join('\n');
}
