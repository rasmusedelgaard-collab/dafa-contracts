// "Available form fields" (release 5, owner item 11): search, grouping and export of the merge
// fields the server can fill in a Word template. The list itself comes from `GET template-fields`.
import type { TemplateField, TemplateFieldCatalog, TemplateFieldGroup } from '../api/types';
import { csvBlob, toCsvText } from './csv';

export const TEMPLATE_FIELD_TYPE_LABEL: Record<TemplateField['type'], string> = {
  Text: 'Text',
  LongText: 'Long text',
  Date: 'Date',
  Number: 'Number',
  Money: 'Amount',
  YesNo: 'Yes/No',
  Person: 'Person',
  Choice: 'Choice',
  MultiChoice: 'Multiple choice',
  Signature: 'Signature',
};

export function matchesField(f: TemplateField, text: string): boolean {
  const words = text.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return true;
  const hay = [f.key, f.placeholder, f.label, f.description, f.example, TEMPLATE_FIELD_TYPE_LABEL[f.type], ...f.aliases, ...f.contractTypeNames].join(' ').toLowerCase();
  return words.every((w) => hay.includes(w));
}

export interface FieldGroup {
  key: TemplateFieldGroup;
  label: string;
  description: string;
  fields: TemplateField[];
}

/** Groups in the catalog's order; groups without a match are left out. */
export function groupFields(catalog: TemplateFieldCatalog, text = '', group: TemplateFieldGroup | '' = '', typeId = ''): FieldGroup[] {
  return catalog.groups
    .filter((g) => !group || g.key === group)
    .map((g) => ({
      ...g,
      fields: catalog.fields.filter((f) => f.group === g.key && matchesField(f, text) && (!typeId || f.contractTypeIds.length === 0 || f.contractTypeIds.includes(typeId))),
    }))
    .filter((g) => g.fields.length > 0);
}

export const TEMPLATE_FIELDS_CSV_HEADER = ['Group', 'Placeholder', 'Label', 'Type', 'Example', 'Description', 'Contract types', 'Also filled as'];

export function templateFieldRows(groups: FieldGroup[]): string[][] {
  return groups.flatMap((g) =>
    g.fields.map((f) => [g.label, f.placeholder, f.label, TEMPLATE_FIELD_TYPE_LABEL[f.type], f.example, f.description, f.contractTypeNames.join(', ') || 'All', f.aliases.map((a) => `{{${a}}}`).join(', ')]),
  );
}

/** Excel-compatible CSV (UTF-8 BOM, `;`, CRLF) of the fields shown. */
export const templateFieldsCsv = (groups: FieldGroup[]): string => toCsvText(TEMPLATE_FIELDS_CSV_HEADER, templateFieldRows(groups));
export const templateFieldsCsvBlob = (groups: FieldGroup[]): Blob => csvBlob(TEMPLATE_FIELDS_CSV_HEADER, templateFieldRows(groups));
