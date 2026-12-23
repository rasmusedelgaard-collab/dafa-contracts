import { useEffect, useRef, useState } from 'react';

/**
 * Shows a document drawn by `docxSrcDoc`, scaled down to the width of the frame when a page is
 * wider. `allow-same-origin` lets the app measure the pages; without `allow-scripts` nothing in
 * the document can run.
 */
export function DocxFrame({ srcDoc, title, onEscape }: { srcDoc: string; title: string; onEscape?: () => void }) {
  const ref = useRef<HTMLIFrameElement>(null);
  const [loaded, setLoaded] = useState(0);
  const escape = useRef(onEscape);
  useEffect(() => {
    escape.current = onEscape;
  }, [onEscape]);

  useEffect(() => {
    const frame = ref.current;
    const doc = frame?.contentDocument;
    const pages = doc?.querySelector<HTMLElement>('.docx-wrapper');
    if (!frame || !doc || !pages) return;
    const fit = () => {
      pages.style.setProperty('zoom', '1');
      const room = doc.documentElement.clientWidth;
      if (room > 0 && pages.scrollWidth > room) pages.style.setProperty('zoom', String(room / pages.scrollWidth));
    };
    // Keys pressed inside a frame do not reach the dialog around it.
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') escape.current?.();
    };
    fit();
    doc.addEventListener('keydown', onKey);
    window.addEventListener('resize', fit);
    return () => {
      doc.removeEventListener('keydown', onKey);
      window.removeEventListener('resize', fit);
    };
  }, [loaded]);

  return <iframe ref={ref} className="docx-frame" title={title} sandbox="allow-same-origin" referrerPolicy="no-referrer" srcDoc={srcDoc} onLoad={() => setLoaded((n) => n + 1)} />;
}
