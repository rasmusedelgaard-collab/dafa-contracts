import { Fragment, useLayoutEffect, useRef, useState, type CSSProperties, type KeyboardEvent, type ReactNode } from 'react';
import { Icon } from './Icon';

export interface Column<T> {
  key: string;
  header: ReactNode;
  /** Makes the header a sort button; the value is the sort field sent to the API. */
  sortKey?: string;
  render: (row: T) => ReactNode;
  className?: string;
  /** Column width (e.g. `42%`) when the table has `fixed` layout. */
  width?: string;
  /** `fit` tables: the narrowest the column may get, in px (default: a px `width`, else 100). */
  minWidth?: number;
  /** `fit` tables: share of the spare width the column takes (default 0: it stays at `minWidth`). */
  grow?: number;
  /** Release 4: a header filter control (register), shown after the header text. */
  filter?: ReactNode;
}

/** Opt-in: one row at a time opens a detail row directly beneath it. */
export interface ExpandableRows<T> {
  /** Key of the open row, or null. */
  key: string | null;
  render: (row: T) => ReactNode;
  /** Id of the detail row of a key, for `aria-controls` on the control that opens it. */
  id: (key: string) => string;
  /** Escape inside the open row or its detail row. */
  onClose: () => void;
}

export interface TableProps<T> {
  columns: Column<T>[];
  rows: T[];
  rowKey: (row: T) => string;
  caption: string;
  /** Current sort, e.g. `notice` or `-notice`. */
  sort?: string;
  onSort?: (sort: string) => void;
  onRowClick?: (row: T) => void;
  selectedKey?: string | null;
  minWidth?: number;
  /** Fixed layout: columns keep their `width`, cell content is clipped instead of widening the column. */
  fixed?: boolean;
  /**
   * Fixed layout sized from `minWidth` and `grow`: the table fills the width while every column
   * fits at its minimum, and scrolls sideways inside its own frame when they do not.
   */
  fit?: boolean;
  /** `fit` tables: this many leading columns stay in view while the table scrolls sideways. */
  stickyColumns?: number;
  expandable?: ExpandableRows<T>;
}

const minOf = <T,>(c: Column<T>) => c.minWidth ?? (c.width?.endsWith('px') ? parseFloat(c.width) : 100);

/** Pixel widths of `fit` columns for the width available (0 = not measured yet: the minimums). */
function fitWidths<T>(columns: Column<T>[], available: number): number[] {
  const mins = columns.map(minOf);
  const total = mins.reduce((a, b) => a + b, 0);
  const spare = available - total;
  if (spare <= 0) return mins;
  const grows = columns.map((c) => c.grow ?? 0);
  const weights = grows.some((g) => g > 0) ? grows : mins;
  const sum = weights.reduce((a, b) => a + b, 0);
  const out = mins.map((m, i) => Math.floor(m + (spare * (weights[i] ?? 0)) / sum));
  // Rounding leftovers go to the first growing column, so the table is exactly as wide as its frame.
  const left = available - out.reduce((a, b) => a + b, 0);
  const first = weights.findIndex((w) => w > 0);
  if (first >= 0) out[first] = (out[first] ?? 0) + left;
  return out;
}

export function Table<T>({ columns, rows, rowKey, caption, sort, onSort, onRowClick, selectedKey, minWidth, fixed, fit, stickyColumns = 0, expandable }: TableProps<T>) {
  const desc = sort?.startsWith('-') ?? false;
  const field = desc ? sort?.slice(1) : sort;
  const wrapRef = useRef<HTMLDivElement>(null);
  // The frame's visible width: sizes `fit` columns and keeps a detail row inside the visible part.
  const [view, setView] = useState(0);
  const measure = !!fit || !!expandable;
  useLayoutEffect(() => {
    const el = wrapRef.current;
    if (!measure || !el) return;
    const read = () => setView(el.clientWidth);
    read();
    if (typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver(read);
    ro.observe(el);
    return () => ro.disconnect();
  }, [measure]);

  const widths = fit ? fitWidths(columns, view) : null;
  const tableWidth = widths ? widths.reduce((a, b) => a + b, 0) : 0;
  // Before the first measurement (and in tests) the table is 100% wide with the minimums as its floor.
  const scrolls = !!widths && view > 0 && tableWidth > view + 1;
  const sticky = widths ? Math.min(stickyColumns, columns.length) : 0;
  const lefts = widths ? widths.map((_, i) => widths.slice(0, i).reduce((a, b) => a + b, 0)) : [];
  const cellClass = (c: Column<T>, i: number) => [c.className, i < sticky && 'table__sticky', i === sticky - 1 && 'table__sticky--edge'].filter(Boolean).join(' ') || undefined;
  const cellStyle = (i: number) => (i < sticky ? { left: lefts[i] } : undefined);

  const tableStyle = widths ? (view > 0 ? { width: tableWidth } : { minWidth: tableWidth }) : minWidth ? { minWidth } : undefined;
  const layoutFixed = fixed || fit;

  /** Escape closes the open row and leaves focus on the control that opened it. */
  const onExpandKey = (key: string) => (e: KeyboardEvent<HTMLTableRowElement>) => {
    if (!expandable || e.key !== 'Escape' || expandable.key !== key) return;
    e.stopPropagation();
    const id = expandable.id(key);
    const control = [...(wrapRef.current?.querySelectorAll<HTMLElement>('[aria-controls]') ?? [])].find((el) => el.getAttribute('aria-controls') === id);
    expandable.onClose();
    control?.focus();
  };

  return (
    <div
      ref={wrapRef}
      className={`table-wrap${scrolls ? ' table-wrap--scrolls' : ''}`}
      style={expandable && view > 0 ? ({ '--table-view': `${view}px` } as CSSProperties) : undefined}
      // A frame that scrolls sideways can be scrolled with the keyboard once focused.
      tabIndex={scrolls ? 0 : undefined}
      role={scrolls ? 'region' : undefined}
      aria-label={scrolls ? `${caption} (scrolls sideways)` : undefined}
    >
      <table className={`table${layoutFixed ? ' table--fixed' : ''}${sticky ? ' table--sticky' : ''}`} style={tableStyle}>
        <caption className="sr-only">{caption}</caption>
        {layoutFixed ? (
          <colgroup>
            {columns.map((c, i) => {
              const w = widths ? widths[i] : c.width;
              return <col key={c.key} className={c.className} style={w !== undefined ? { width: w } : undefined} />;
            })}
          </colgroup>
        ) : null}
        <thead>
          <tr>
            {columns.map((c, i) => {
              const active = !!c.sortKey && c.sortKey === field;
              return (
                <th key={c.key} scope="col" className={cellClass(c, i)} style={cellStyle(i)} aria-sort={active ? (desc ? 'descending' : 'ascending') : undefined}>
                  <span className={c.filter ? 'th-inner' : undefined}>
                    {c.sortKey && onSort ? (
                      <button type="button" className="table__sort" data-active={active} onClick={() => onSort(active && !desc ? `-${c.sortKey}` : (c.sortKey ?? ''))}>
                        {c.header}
                        <Icon name={active && desc ? 'chevronUp' : 'chevronDown'} size={12} stroke={2.4} />
                      </button>
                    ) : (
                      c.header
                    )}
                    {c.filter}
                  </span>
                </th>
              );
            })}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => {
            const key = rowKey(row);
            const open = !!expandable && expandable.key === key;
            const selected = selectedKey === key || open;
            const cls = [onRowClick && 'table__row--click', selected && 'table__row--selected', open && 'table__row--open'].filter(Boolean).join(' ') || undefined;
            const onKeyDown = (e: KeyboardEvent<HTMLTableRowElement>) => {
              if (onRowClick && e.target === e.currentTarget && (e.key === 'Enter' || e.key === ' ')) {
                e.preventDefault();
                onRowClick(row);
              }
              if (expandable) onExpandKey(key)(e);
            };
            return (
              <Fragment key={key}>
                <tr className={cls} aria-current={selectedKey === key ? 'true' : undefined} onClick={onRowClick ? () => onRowClick(row) : undefined} onKeyDown={onRowClick || expandable ? onKeyDown : undefined}>
                  {columns.map((c, i) => (
                    <td key={c.key} className={cellClass(c, i)} style={cellStyle(i)}>
                      {c.render(row)}
                    </td>
                  ))}
                </tr>
                {open && expandable ? (
                  <tr className="table__detail" id={expandable.id(key)} onKeyDown={onExpandKey(key)}>
                    <td colSpan={columns.length}>
                      <div className="table__detail-inner">{expandable.render(row)}</div>
                    </td>
                  </tr>
                ) : null}
              </Fragment>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
