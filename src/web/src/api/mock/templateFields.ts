// The catalog of merge fields a Word template can use (docs/CONTRACT_V5.md §7). The mock builds
// it from the same data the real generator uses: standard contract fields plus the active
// custom fields.
import type { CustomFieldDef, Id, NamedRef, TemplateField, TemplateFieldCatalog, TemplateFieldGroup, TemplateFieldType } from '../types';

type Row = [key: string, label: string, type: TemplateFieldType, example: string, description: string, aliases?: string[]];

const STANDARD: Record<Exclude<TemplateFieldGroup, 'Custom'>, Row[]> = {
  Contract: [
    ['contract.title', 'Title', 'Text', 'Raw material supply – rubber compounds', 'The title of the contract.', ['title']],
    ['contract.no', 'Contract number', 'Text', 'C-2026-0187', 'Assigned by the app when the draft is saved.', ['contractNo']],
    ['contract.type', 'Contract type', 'Choice', 'Supplier – direct materials', 'The contract type chosen on the form.', ['type']],
    ['contract.status', 'Status', 'Choice', 'Draft', 'Draft, In approval, Approved, Active, Notice given, Expired or Terminated.'],
    ['contract.summary', 'Summary', 'LongText', 'Three-year supply of EPDM compounds with annual price review.', 'The short summary on the contract.', ['summary']],
    ['contract.governingLaw', 'Governing law', 'Text', 'Danish law', 'Governing law and venue.', ['governingLaw']],
    ['contract.paymentTerms', 'Payment terms', 'Text', 'Net 60 days', 'Payment terms as written on the contract.', ['paymentTerms']],
    ['contract.priceAdjustment', 'Price adjustment', 'Text', 'Annual, net price index', 'How prices are adjusted.', ['priceAdjustment']],
    ['contract.liabilityCap', 'Liability cap', 'Text', '100% of annual value', 'The agreed limit of liability.', ['liabilityCap']],
    ['contract.exclusivity', 'Exclusivity', 'Text', 'None', 'Exclusivity or non-compete terms.', ['exclusivity']],
    ['contract.changeOfControl', 'Change of control', 'YesNo', 'No', 'Whether the contract has a change-of-control clause.'],
    ['contract.autoRenew', 'Automatic renewal', 'YesNo', 'Yes', 'Whether the contract renews automatically.'],
    ['contract.renewalMonths', 'Renewal period (months)', 'Number', '12', 'Length of each renewal period.', ['renewalMonths']],
    ['contract.noticePeriodDays', 'Notice period (days)', 'Number', '90', 'Days of notice before the end date.', ['noticePeriodDays']],
    ['contract.tags', 'Tags', 'MultiChoice', 'Strategic, ESG clause', 'The tags on the contract, comma separated.'],
    ['contract.url', 'Link to the contract', 'Text', 'https://contracts.dafa.example/contracts/…', 'Opens the contract in the app.'],
  ],
  Dates: [
    ['contract.startDate', 'Start date', 'Date', '01-01-2027', 'First day of the term.', ['startDate']],
    ['contract.endDate', 'End date', 'Date', '31-12-2029', 'Last day of the term; "Open-ended" when there is none.', ['endDate']],
    ['contract.noticeDeadline', 'Notice deadline', 'Date', '02-10-2029', 'End date minus the notice period.'],
    ['contract.signedDate', 'Signed date', 'Date', '15-12-2026', 'Filled when the contract is signed.'],
    ['contract.priceAdjustmentDate', 'Next price adjustment', 'Date', '01-01-2028', 'The next date prices may be adjusted.'],
    ['today', "Today's date", 'Date', '02-12-2026', 'The day the document is generated.'],
  ],
  Values: [
    ['contract.annualValue', 'Annual value', 'Money', '4.200.000', 'Annual value in the contract currency, with separators.', ['annualValue']],
    ['contract.totalValue', 'Total value', 'Money', '12.600.000', 'Total value in the contract currency.', ['totalValue']],
    ['contract.currency', 'Currency', 'Choice', 'DKK', 'ISO code of the contract currency.', ['currency']],
    ['contract.annualValueDkk', 'Annual value in DKK', 'Money', '4.200.000', 'Converted with the rate in Settings > Currencies.'],
    ['contract.totalValueDkk', 'Total value in DKK', 'Money', '12.600.000', 'Converted with the rate in Settings > Currencies.'],
  ],
  People: [
    ['owner.name', 'Owner – name', 'Person', 'Mette Kjær', 'The contract owner.', ['owner']],
    ['owner.email', 'Owner – e-mail', 'Text', 'mette.kjaer@dafa.example', 'E-mail of the owner.'],
    ['owner.title', 'Owner – job title', 'Text', 'Purchasing manager', 'Job title of the owner.'],
    ['delegate.name', 'Delegate – name', 'Person', 'Jonas Bak', 'The delegate, when one is set.'],
    ['delegate.email', 'Delegate – e-mail', 'Text', 'jonas.bak@dafa.example', 'E-mail of the delegate.'],
    ['responsible.name', 'Responsible – name', 'Person', 'Camilla Frost', 'The day-to-day responsible person.'],
    ['responsible.email', 'Responsible – e-mail', 'Text', 'camilla.frost@dafa.example', 'E-mail of the responsible person.'],
    ['department.name', 'Department', 'Choice', 'Purchasing', 'The department the contract belongs to.', ['department']],
  ],
  Entity: [
    ['entity.name', 'Legal entity', 'Choice', 'DAFA A/S', 'The DAFA company that is party to the contract.', ['entity']],
    ['entity.country', 'Legal entity – country', 'Text', 'DK', 'Country code of the legal entity.'],
  ],
  Counterparty: [
    ['counterparty.name', 'Counterparty – name', 'Text', 'Nordpolymer Compounds ApS', 'Name from the counterparty master record.', ['counterparty']],
    ['counterparty.vatNo', 'Counterparty – VAT number', 'Text', 'DK12345678', 'VAT number from the master record.'],
    ['counterparty.country', 'Counterparty – country', 'Text', 'DK', 'Country code.'],
    ['counterparty.city', 'Counterparty – city', 'Text', 'Vejle', 'City.'],
    ['counterparty.email', 'Counterparty – e-mail', 'Text', 'contracts@nordpolymer.example', 'Contact e-mail.'],
    ['counterparty.phone', 'Counterparty – phone', 'Text', '+45 75 00 00 00', 'Contact phone.'],
  ],
  Signature: [
    ['signature.dafa.name', 'DAFA signatory – name', 'Signature', 'Rasmus Holm', 'Name of the person signing for DAFA.'],
    ['signature.dafa.title', 'DAFA signatory – title', 'Signature', 'Group CFO', 'Job title of the DAFA signatory.'],
    ['signature.dafa.date', 'DAFA signature date', 'Signature', '15-12-2026', 'Filled when DAFA signs.'],
    ['signature.counterparty.name', 'Counterparty signatory – name', 'Signature', 'Lars Bjerre', 'Name of the person signing for the counterparty.'],
    ['signature.counterparty.title', 'Counterparty signatory – title', 'Signature', 'Sales director', 'Job title of the counterparty signatory.'],
    ['signature.counterparty.date', 'Counterparty signature date', 'Signature', '16-12-2026', 'Filled when the counterparty signs.'],
    ['signature.block', 'Signature block', 'Signature', '(signature lines)', 'Where the e-signature provider places the signature lines of all signatories.'],
  ],
  System: [
    ['app.name', 'App name', 'Text', 'DAFA Contracts', 'The name of this app.'],
    ['user.name', 'Generated by', 'Person', 'Mette Kjær', 'The user who generates the document.'],
  ],
};

export const TEMPLATE_FIELD_GROUPS: TemplateFieldCatalog['groups'] = [
  { key: 'Contract', label: 'Contract', description: 'Standard fields of the contract.' },
  { key: 'Dates', label: 'Dates', description: 'Term, notice and signing dates.' },
  { key: 'Values', label: 'Values', description: 'Amounts and currency.' },
  { key: 'People', label: 'People', description: 'Owner, delegate, responsible and department.' },
  { key: 'Entity', label: 'Legal entity', description: 'The DAFA company on the contract.' },
  { key: 'Counterparty', label: 'Counterparty', description: 'From the counterparty master data.' },
  { key: 'Custom', label: 'Custom fields', description: 'Active custom fields from Settings > Custom fields.' },
  { key: 'Signature', label: 'Signature', description: 'Signatories and signature lines.' },
  { key: 'System', label: 'System', description: 'Values the app adds.' },
];

const CUSTOM_TYPE: Record<string, TemplateFieldType> = { Text: 'Text', LongText: 'LongText', Number: 'Number', Money: 'Money', Date: 'Date', YesNo: 'YesNo', Choice: 'Choice', MultiChoice: 'MultiChoice', Person: 'Person', Url: 'Text' };

function customExample(d: CustomFieldDef): string {
  const options = (d as { options?: string[] }).options ?? [];
  switch (d.type as string) {
    case 'Number':
      return '12';
    case 'Money':
      return '250.000';
    case 'Date':
      return '01-03-2027';
    case 'YesNo':
      return 'Yes';
    case 'Choice':
      return options[0] ?? 'Option';
    case 'MultiChoice':
      return options.slice(0, 2).join(', ') || 'Option A, Option B';
    case 'Person':
      return 'Mette Kjær';
    default:
      return 'Text';
  }
}

export function buildTemplateFields(customFields: CustomFieldDef[], contractTypes: NamedRef[], now: string): TemplateFieldCatalog {
  const fields: TemplateField[] = [];
  for (const g of TEMPLATE_FIELD_GROUPS) {
    if (g.key === 'Custom') {
      for (const d of customFields.filter((x) => x.isActive)) {
        const typeIds: Id[] = d.contractTypeIds ?? [];
        fields.push({
          key: `custom.${d.key}`,
          placeholder: `{{custom.${d.key}}}`,
          aliases: [`cf.${d.key}`],
          label: d.label,
          group: 'Custom',
          type: CUSTOM_TYPE[d.type as string] ?? 'Text',
          example: customExample(d),
          description: (d as { helpText?: string | null }).helpText || `Custom field "${d.label}".`,
          source: 'Custom',
          contractTypeIds: [...typeIds],
          contractTypeNames: typeIds.map((id) => contractTypes.find((t) => t.id === id)?.name ?? 'Unknown type'),
          customFieldId: d.id,
        });
      }
      continue;
    }
    for (const [key, label, type, example, description, aliases] of STANDARD[g.key]) {
      fields.push({ key, placeholder: `{{${key}}}`, aliases: aliases ?? [], label, group: g.key, type, example, description, source: g.key === 'Signature' ? 'Signature' : 'Standard', contractTypeIds: [], contractTypeNames: [], customFieldId: null });
    }
  }
  return { groups: TEMPLATE_FIELD_GROUPS.map((g) => ({ ...g })), fields, generatedAt: now };
}

// ----- Filling a template (intake/from-template) -----

/** "title" -> "contract.title", "cf.costCentre" -> "custom.costCentre"; unknown names stay as they are. */
export function canonicalFieldKey(name: string): string {
  const n = name.trim().toLowerCase();
  for (const rows of Object.values(STANDARD)) {
    for (const row of rows) {
      if (row[0].toLowerCase() === n || row[5]?.some((a) => a.toLowerCase() === n)) return row[0];
    }
  }
  if (n.startsWith('cf.') && n.length > 3) return `custom.${name.trim().slice(3)}`;
  return name.trim();
}

type Named = { name: string } | undefined;
type Person = { name: string; email: string; title?: string | null } | undefined;
export interface TemplateSources {
  entity?: { name: string; country?: string | null };
  department?: Named;
  type?: Named;
  counterparty?: { name: string; vatNo?: string | null; country?: string | null; city?: string | null; email?: string | null; phone?: string | null };
  owner?: Person;
  delegate?: Person;
  responsible?: Person;
  appName: string;
  userName: string;
  today: string;
}
export const TEMPLATE_ID_KEYS = ['entityId', 'departmentId', 'typeId', 'supplierId', 'counterpartyId', 'ownerId', 'delegateId', 'responsibleId'];

/**
 * As the API: the form's values under their dotted keys (whichever name they were sent by; a
 * filled value wins over an empty one), completed from the rows behind the ids the form sent.
 * The ids themselves are never values.
 */
export function templateValues(fields: Record<string, string>, src: TemplateSources): Record<string, string> {
  const values: Record<string, string> = {};
  for (const [name, value] of Object.entries(fields)) {
    if (TEMPLATE_ID_KEYS.some((k) => k.toLowerCase() === name.trim().toLowerCase())) continue;
    const key = canonicalFieldKey(name);
    if (!values[key]) values[key] = (value ?? '').trim();
  }
  const derived: Record<string, string | null | undefined> = {
    'contract.type': src.type?.name,
    'contract.status': 'Draft',
    today: src.today,
    'owner.name': src.owner?.name,
    'owner.email': src.owner?.email,
    'owner.title': src.owner?.title,
    'delegate.name': src.delegate?.name,
    'delegate.email': src.delegate?.email,
    'responsible.name': src.responsible?.name,
    'responsible.email': src.responsible?.email,
    'department.name': src.department?.name,
    'entity.name': src.entity?.name,
    'entity.country': src.entity?.country,
    'counterparty.name': src.counterparty?.name,
    'counterparty.vatNo': src.counterparty?.vatNo,
    'counterparty.country': src.counterparty?.country,
    'counterparty.city': src.counterparty?.city,
    'counterparty.email': src.counterparty?.email,
    'counterparty.phone': src.counterparty?.phone,
    'app.name': src.appName,
    'user.name': src.userName,
  };
  for (const [key, value] of Object.entries(derived)) if (!values[key] && value) values[key] = value;
  return values;
}

/** Replaces `{{name}}` (dotted keys and older names alike); a placeholder without a value stays visible as `[name]`. */
export function fillTemplate(body: string, values: Record<string, string>): string {
  return body.replace(/\{\{\s*([\w.]+)\s*\}\}/g, (_m, name: string) => values[canonicalFieldKey(name)] || `[${name}]`);
}
