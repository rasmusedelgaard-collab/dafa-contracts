// A popup rendered in a portal and positioned to its trigger with `position: fixed`, so it is
// never clipped by a dialog, card or table with `overflow` (release 5, owner item 4).
import { useEffect, useState, type CSSProperties, type RefObject } from 'react';

export interface FloatingOptions {
  /** Space between trigger and popup. */
  gap?: number;
  /** Largest height the popup may take; it scrolls inside. */
  maxHeight?: number;
  /** The popup is at least this wide (and at least as wide as the trigger). */
  minWidth?: number;
  /** Called when the trigger leaves the visible area (scrolled away): the popup should close. */
  onAway?: () => void;
}

export interface FloatingPosition {
  style: CSSProperties;
  placement: 'bottom' | 'top';
}

const MARGIN = 8;

interface Box {
  top: number;
  bottom: number;
  left: number;
  right: number;
  width: number;
}

/** The part of the layout viewport the user can see (above an on-screen keyboard). */
function viewport(): { top: number; bottom: number; left: number; right: number } {
  const vv = typeof window !== 'undefined' ? window.visualViewport : null;
  const width = document.documentElement.clientWidth || window.innerWidth;
  if (vv && vv.height > 0) return { top: vv.offsetTop, bottom: vv.offsetTop + vv.height, left: 0, right: width };
  return { top: 0, bottom: window.innerHeight, left: 0, right: width };
}

/**
 * Pure placement: below the trigger when the list fits there (or there is more room below than
 * above), otherwise above (flip); moved sideways to stay inside the viewport (shift); never
 * taller than the room there is.
 */
export function place(anchor: Box, view: { top: number; bottom: number; left: number; right: number }, options: FloatingOptions = {}): FloatingPosition {
  const gap = options.gap ?? 4;
  const want = options.maxHeight ?? 300;
  const below = view.bottom - anchor.bottom - gap - MARGIN;
  const above = anchor.top - view.top - gap - MARGIN;
  const placement: 'bottom' | 'top' = below >= Math.min(want, 200) || below >= above ? 'bottom' : 'top';
  const room = Math.max(96, Math.floor(placement === 'bottom' ? below : above));
  const viewWidth = view.right - view.left;
  const width = Math.min(Math.max(anchor.width, options.minWidth ?? 0), viewWidth - 2 * MARGIN);
  const left = Math.round(Math.min(Math.max(anchor.left, view.left + MARGIN), view.right - MARGIN - width));
  const style: CSSProperties = { position: 'fixed', left, width, maxHeight: Math.min(want, room) };
  if (placement === 'bottom') style.top = Math.round(anchor.bottom + gap);
  else style.bottom = Math.round(window.innerHeight - anchor.top + gap);
  return { style, placement };
}

function scrollParent(el: HTMLElement | null): HTMLElement | null {
  for (let p = el?.parentElement ?? null; p; p = p.parentElement) {
    const o = getComputedStyle(p).overflowY;
    if ((o === 'auto' || o === 'scroll') && p.scrollHeight > p.clientHeight) return p;
  }
  return null;
}

/**
 * Where the portal goes: the dialog the trigger is in (so the popup stays inside the modal for
 * screen readers and the focus trap), otherwise the body. `position: fixed` keeps it out of
 * every `overflow` clip either way.
 */
export function floatingRoot(anchor: HTMLElement | null): HTMLElement {
  return anchor?.closest<HTMLElement>('[role="dialog"]') ?? document.body;
}

/**
 * Position of a popup for `anchor` while `open`. Follows the trigger every frame, so scrolling,
 * resizing, an opening keyboard or a layout change keeps it attached; when the trigger is
 * scrolled out of sight `onAway` is called.
 */
export function useFloating(open: boolean, anchor: RefObject<HTMLElement | null>, options: FloatingOptions = {}): FloatingPosition | null {
  const [pos, setPos] = useState<FloatingPosition | null>(null);
  const { gap, maxHeight, minWidth, onAway } = options;
  useEffect(() => {
    if (!open) {
      setPos(null);
      return;
    }
    let frame = 0;
    let last = '';
    let stopped = false;
    const raf = typeof requestAnimationFrame === 'function' ? requestAnimationFrame : (fn: FrameRequestCallback) => window.setTimeout(() => fn(0), 16);
    const caf = typeof cancelAnimationFrame === 'function' ? cancelAnimationFrame : (id: number) => window.clearTimeout(id);
    const tick = () => {
      if (stopped) return;
      const el = anchor.current;
      if (el) {
        const r = el.getBoundingClientRect();
        const view = viewport();
        const scroller = scrollParent(el);
        const clip = scroller?.getBoundingClientRect();
        const measured = r.width > 0 || r.height > 0;
        const away = measured && (r.bottom < view.top || r.top > view.bottom || (clip ? r.bottom < clip.top + 2 || r.top > clip.bottom - 2 : false));
        if (away) {
          onAway?.();
        } else {
          const next = place(r, view, { gap, maxHeight, minWidth });
          const key = JSON.stringify(next);
          if (key !== last) {
            last = key;
            setPos(next);
          }
        }
      }
      frame = raf(tick);
    };
    tick();
    return () => {
      stopped = true;
      caf(frame);
    };
  }, [open, anchor, gap, maxHeight, minWidth, onAway]);
  return open ? pos : null;
}
