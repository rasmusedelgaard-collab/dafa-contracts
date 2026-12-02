// Excel-compatible CSV: UTF-8 with BOM, `;` as separator, CRLF, every value quoted, and a guard
// against formula injection (a value starting with = + - @ gets a leading apostrophe).
const BOM = String.fromCharCode(0xfeff);

export function csvCell(value: string | number | null | undefined): string {
  let s = value === null || value === undefined ? '' : String(value);
  if (/^[=+\-@\t\r]/.test(s) && !/^-?\d+([.,]\d+)?$/.test(s)) s = `'${s}`;
  return `"${s.replace(/"/g, '""')}"`;
}

export function toCsvText(header: string[], rows: (string | number | null | undefined)[][]): string {
  return BOM + [header, ...rows].map((r) => r.map(csvCell).join(';')).join('\r\n') + '\r\n';
}

export function csvBlob(header: string[], rows: (string | number | null | undefined)[][]): Blob {
  return new Blob([toCsvText(header, rows)], { type: 'text/csv;charset=utf-8' });
}
