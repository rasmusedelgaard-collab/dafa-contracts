// Settings > Templates > "Available form fields" (release 5, owner item 11): every placeholder
// the app can fill in a Word template, from `GET template-fields`, searchable and grouped, with
// "Copy placeholder", an Excel-compatible CSV export and a print view.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { TemplateField, TemplateFieldGroup } from '../../api/types';
import { useApi, useLookups } from '../../app/context';
import { Button, Card, EmptyState, ErrorState, Pill, Select, SkeletonRows, useToast } from '../../components';
import { todayIso } from '../../lib/dates';
import { plural, saveBlob } from '../../lib/format';
import { TEMPLATE_FIELD_TYPE_LABEL, groupFields, templateFieldsCsvBlob } from '../../lib/templateFields';
import { SectionHead } from './common';

async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    /* fall through to the selection fallback */
  }
  try {
    const el = document.createElement('textarea');
    el.value = text;
    el.setAttribute('readonly', '');
    el.style.position = 'fixed';
    el.style.opacity = '0';
    document.body.appendChild(el);
    el.select();
    const ok = document.execCommand('copy');
    el.remove();
    return ok;
  } catch {
    return false;
  }
}

function FieldRow({ field: f, onCopy }: { field: TemplateField; onCopy: (f: TemplateField) => void }) {
  return (
    <tr>
      <td className="ff__key">
        <code className="code-chip">{f.placeholder}</code>
        {f.aliases.length > 0 ? <span className="caption ff__alias">Also: {f.aliases.map((a) => `{{${a}}}`).join(', ')}</span> : null}
      </td>
      <th scope="row" className="ff__label">
        {f.label}
        <span className="caption ff__desc">{f.description}</span>
        {f.contractTypeNames.length > 0 ? <span className="caption ff__types">Only for: {f.contractTypeNames.join(', ')}</span> : null}
      </th>
      <td className="ff__type">
        <Pill tone={f.source === 'Custom' ? 'blue' : f.source === 'Signature' ? 'amber' : 'gray'} small>
          {TEMPLATE_FIELD_TYPE_LABEL[f.type]}
        </Pill>
      </td>
      <td className="ff__example">{f.example}</td>
      <td className="ff__copy no-print">
        <Button variant="secondary" size="sm" icon="link" onClick={() => onCopy(f)} aria-label={`Copy placeholder ${f.placeholder}`}>
          Copy
        </Button>
      </td>
    </tr>
  );
}

export function FormFieldsReference() {
  const api = useApi();
  const lookups = useLookups();
  const toast = useToast();
  const q = useQuery({ queryKey: ['template-fields'], queryFn: () => api.getTemplateFields(), staleTime: 60_000 });
  const [text, setText] = useState('');
  const [group, setGroup] = useState<TemplateFieldGroup | ''>('');
  const [typeId, setTypeId] = useState('');
  const groups = q.data ? groupFields(q.data, text, group, typeId) : [];
  const count = groups.reduce((n, g) => n + g.fields.length, 0);
  const filtered = !!text.trim() || !!group || !!typeId;

  const copy = async (f: TemplateField) => {
    if (await copyText(f.placeholder)) toast.show(`${f.placeholder} copied`);
    else toast.error(new Error('copy'), `Copy it by hand: ${f.placeholder}`);
  };
  const exportCsv = () => {
    saveBlob(templateFieldsCsvBlob(groups), `template-form-fields-${todayIso()}.csv`);
    toast.show(`${plural(count, 'field')} exported for Excel`);
  };
  const print = () => {
    document.body.classList.add('print-form-fields');
    const done = () => {
      document.body.classList.remove('print-form-fields');
      window.removeEventListener('afterprint', done);
    };
    window.addEventListener('afterprint', done);
    window.print();
    // Browsers without `afterprint` (and tests): clear it after the dialog has had time to open.
    window.setTimeout(done, 60_000);
  };

  return (
    <div className="ff" id="form-fields">
      <SectionHead
        sub
        title="Available form fields"
        text="Every placeholder the app can fill in a Word template. Type a placeholder in the template exactly as shown, including the double braces; the value is filled in when a contract is created from the template."
        action={
          <span className="row-flex no-print" style={{ gap: 8 }}>
            <Button variant="secondary" icon="download" disabled={count === 0} onClick={exportCsv}>
              Export to Excel (CSV)
            </Button>
            <Button variant="secondary" icon="doc" disabled={count === 0} onClick={print}>
              Print
            </Button>
          </span>
        }
      />
      <div className="toolbar no-print">
        <label className="search-pill ff__search">
          <span className="sr-only">Search form fields</span>
          <input type="search" placeholder="Search by name, placeholder or description" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
        <Select className="ff__filter" aria-label="Group" value={group} placeholder="All groups" options={(q.data?.groups ?? []).map((g) => ({ value: g.key, label: g.label }))} onChange={(e) => setGroup(e.target.value as TemplateFieldGroup | '')} />
        <Select className="ff__filter" aria-label="Contract type" value={typeId} placeholder="All contract types" options={lookups.contractTypes.filter((t) => t.isActive !== false).map((t) => ({ value: t.id, label: t.name }))} onChange={(e) => setTypeId(e.target.value)} />
        <div className="spacer" />
        <span className="caption" aria-live="polite">
          {q.data ? `${plural(count, 'field')}${filtered ? ` of ${q.data.fields.length}` : ''}` : ''}
        </span>
      </div>
      {q.isLoading ? (
        <Card>
          <SkeletonRows rows={8} label="Loading the form fields" />
        </Card>
      ) : q.isError || !q.data ? (
        <Card>
          <ErrorState text="The form fields could not be loaded." onRetry={() => void q.refetch()} />
        </Card>
      ) : groups.length === 0 ? (
        <Card>
          <EmptyState compact icon="search" title="No field matches" text="Try another word, or clear the search and filters." />
        </Card>
      ) : (
        groups.map((g) => (
          <Card clip key={g.key} className="ff__group" aria-labelledby={`ff-${g.key}`}>
            <div className="card-band">
              <div className="card-band__text">
                <h3 className="card-band__title" id={`ff-${g.key}`}>
                  {g.label} <span className="ff__count">{g.fields.length}</span>
                </h3>
                <p className="card-band__sub">{g.description}</p>
              </div>
            </div>
            <div className="table-wrap">
              <table className="table ff__table">
                <caption className="sr-only">{g.label}: form fields</caption>
                <thead>
                  <tr>
                    <th scope="col" className="ff__key">
                      Placeholder
                    </th>
                    <th scope="col">Field</th>
                    <th scope="col" className="ff__type">
                      Type
                    </th>
                    <th scope="col" className="ff__example">
                      Example
                    </th>
                    <th scope="col" className="ff__copy no-print">
                      <span className="sr-only">Copy</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {g.fields.map((f) => (
                    <FieldRow key={f.key} field={f} onCopy={(x) => void copy(x)} />
                  ))}
                </tbody>
              </table>
            </div>
          </Card>
        ))
      )}
    </div>
  );
}
