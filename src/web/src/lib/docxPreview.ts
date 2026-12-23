// Draws a Word file as pages, for the preview window. The result is the `srcdoc` of an iframe that
// cannot run scripts (`sandbox` without `allow-scripts`), with a Content-Security-Policy that
// blocks everything the file does not carry itself, so an uploaded template can only be looked at.
import { renderAsync } from 'docx-preview';

export const DOCX_CSP = "default-src 'none'; img-src data:; font-src data:; style-src 'unsafe-inline'";

/** What Word uses when a file says nothing: Times New Roman 10 pt on A4 with 2.5 cm margins. */
const PAGE_CSS = `
html, body { margin: 0; background: #e6e9ee; }
body { font: 10pt/1.2 "Times New Roman", Times, serif; color: #000; }
.docx-wrapper { background: none !important; padding: 20px !important; width: max-content; min-width: 100%; box-sizing: border-box; }
.docx-wrapper > section.docx { box-shadow: 0 1px 6px rgba(0, 0, 0, .25) !important; margin-bottom: 20px !important; }
section.docx.page-default { width: 210mm; min-height: 297mm; padding: 2.5cm; box-sizing: border-box; }
`;

export async function docxSrcDoc(file: Blob): Promise<string> {
  const body = document.createElement('div');
  const styles = document.createElement('div');
  await renderAsync(file, body, styles, {
    inWrapper: true,
    breakPages: true,
    // Word saves where its pages broke; following that gives the same pages as in Word.
    ignoreLastRenderedPageBreak: false,
    useBase64URL: true,
    // HTML embedded in a Word file is not drawn.
    renderAltChunks: false,
    renderComments: false,
  });
  // A preview is for looking: links in the document lead nowhere.
  for (const a of body.querySelectorAll('a')) a.removeAttribute('href');
  for (const page of body.querySelectorAll<HTMLElement>('section.docx')) if (!page.style.width) page.classList.add('page-default');
  return `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="${DOCX_CSP}">${styles.innerHTML}<style>${PAGE_CSS}</style></head><body>${body.innerHTML}</body></html>`;
}
