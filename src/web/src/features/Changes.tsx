// "From -> To" per changed field, as shown in the audit log and on a contract's Activity tab
// (release 5, owner item 9). Values are formatted per the General settings.
import type { AuditChange } from '../api/types';
import { Icon } from '../components';
import { EMPTY_VALUE, formatAuditValue } from '../lib/audit';

export function ChangesTable({ changes, caption }: { changes: AuditChange[]; caption: string }) {
  return (
    <table className="changes">
      <caption className="sr-only">{caption}</caption>
      <thead>
        <tr>
          <th scope="col">Field</th>
          <th scope="col">From</th>
          <th scope="col" aria-hidden="true" className="changes__arrow" />
          <th scope="col">To</th>
        </tr>
      </thead>
      <tbody>
        {changes.map((c, i) => {
          const from = formatAuditValue(c.from, c);
          const to = formatAuditValue(c.to, c);
          return (
            <tr key={`${c.field}-${i}`}>
              <th scope="row">{c.label}</th>
              <td className={`changes__from${from === EMPTY_VALUE ? ' changes__empty' : ''}`} data-label="From">
                {from === EMPTY_VALUE ? 'Empty' : from}
              </td>
              <td className="changes__arrow" aria-hidden="true">
                <Icon name="chevronRight" size={14} stroke={2.4} />
              </td>
              <td className={`changes__to${to === EMPTY_VALUE ? ' changes__empty' : ''}`} data-label="To">
                {to === EMPTY_VALUE ? 'Empty' : to}
              </td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}
