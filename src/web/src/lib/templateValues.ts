// What the New contract form sends to `POST intake/from-template` (docs/CONTRACT_V5.md §7).
// The server fills a Word template from ONE table of placeholders (`GET template-fields`). It
// takes a value under its dotted key (`contract.title`) or an older name (`title`), and looks up
// the rest from the ids among the fields (owner, delegate, responsible, entity, department, type,
// counterparty). So the form sends every field it has plus the ids: a template that uses
// `{{owner.name}}`, `{{counterparty.vatNo}}` or `{{custom.costCentre}}` is then filled as the
// "Available form fields" list promises.
import type { CustomFieldDef, CustomFieldValue } from '../api/types';
import { formatDate, isIsoDate, noticeDeadline } from './dates';
import { parseAmount, parseWhole, type ContractDraft } from './validation';

/** The ids the server resolves to names, e-mail, title, VAT number and the like. They are never written into a document. */
export const TEMPLATE_ID_FIELDS = ['entityId', 'departmentId', 'typeId', 'supplierId', 'ownerId', 'delegateId', 'responsibleId'] as const;

/**
 * "1250000.5" -> "1,250,000.5": grouped the way the server writes its own amounts (the DKK
 * fields) and can read back to convert to DKK. Empty or not a number -> "".
 */
export function templateAmount(text: string): string {
  const n = parseAmount(text);
  if (n === null || Number.isNaN(n)) return '';
  return n.toLocaleString('en-US', { maximumFractionDigits: 2 });
}

const yesNo = (v: boolean | null | undefined): string => (v === true ? 'Yes' : v === false ? 'No' : '');

function customText(value: CustomFieldValue | undefined, def: CustomFieldDef, userName: (id: string) => string | undefined): string {
  if (value === null || value === undefined || value === '') return '';
  if (typeof value === 'boolean') return yesNo(value);
  if (typeof value === 'number') return def.type === 'Money' ? templateAmount(String(value)) : String(value);
  if (Array.isArray(value)) return value.join(', ');
  if (typeof value === 'object') return `${templateAmount(String(value.amount))} ${value.currency}`.trim();
  if (def.type === 'Date' && isIsoDate(value)) return formatDate(value, '');
  if (def.type === 'Person') return userName(value) ?? '';
  return value;
}

export interface TemplateValueContext {
  /** Name of the chosen legal entity (also sent as `entityId`). */
  entityName?: string;
  customFields: CustomFieldDef[];
  userName: (id: string) => string | undefined;
}

export function templateFieldValues(draft: ContractDraft, ctx: TemplateValueContext): Record<string, string> {
  const notice = parseWhole(draft.noticePeriodDays);
  const deadline = draft.openEnded || !draft.endDate ? null : noticeDeadline(draft.endDate, notice !== null && !Number.isNaN(notice) ? notice : null);
  const fields: Record<string, string> = {
    // The server names the generated file after `title`.
    title: draft.title,
    'contract.title': draft.title,
    'contract.summary': draft.summary,
    'contract.governingLaw': draft.governingLaw,
    'contract.paymentTerms': draft.paymentTerms,
    'contract.priceAdjustment': draft.priceAdjustment,
    'contract.liabilityCap': draft.liabilityCap,
    'contract.exclusivity': draft.exclusivity,
    'contract.changeOfControl': yesNo(draft.changeOfControl),
    'contract.autoRenew': yesNo(draft.autoRenew),
    'contract.renewalMonths': draft.renewalMonths,
    'contract.noticePeriodDays': draft.noticePeriodDays,
    'contract.startDate': formatDate(draft.startDate, ''),
    'contract.endDate': draft.openEnded ? 'further notice' : formatDate(draft.endDate, ''),
    // Calculated here: the server only derives it from an end date in yyyy-MM-dd, and the dates above are written as the user reads them.
    'contract.noticeDeadline': deadline ? formatDate(deadline, '') : '',
    'contract.priceAdjustmentDate': formatDate(draft.priceAdjustmentDate, ''),
    'contract.annualValue': templateAmount(draft.annualValue),
    'contract.totalValue': templateAmount(draft.totalValue),
    'contract.currency': draft.currency,
    'entity.name': ctx.entityName ?? '',
    'counterparty.name': draft.counterpartyName,
  };
  for (const key of TEMPLATE_ID_FIELDS) {
    const id = draft[key];
    if (id) fields[key] = id;
  }
  for (const def of ctx.customFields) {
    if (!def.isActive) continue;
    const text = customText(draft.customFields[def.key], def, ctx.userName);
    if (text) fields[`custom.${def.key}`] = text;
  }
  return fields;
}
