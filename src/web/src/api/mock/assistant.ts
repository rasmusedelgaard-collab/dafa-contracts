// Mock of the AI assistant (December 2026): the same keyword rules as the backend's test-mode model
// (RuleBasedAssistantModel), answering from the mock API's own access-filtered calls as the signed-in user.
import type { Api } from '../api';
import type { AssistantAnswer, AssistantChatMessage, AssistantCitation, AssistantSettings } from '../assistant';
import { ASSISTANT_TEST_PROVIDER } from '../assistant';
import type { ContractListItem, Me, Role } from '../types';
import { addDays } from '../../lib/dates';
import { forbidden, invalidFields, problem } from './problems';
import type { Db, DocumentRec } from './db';
import { label } from './documents';

const ALL_ROLES: Role[] = ['Reader', 'ContractOwner', 'Approver', 'Admin'];

export const ASSISTANT_HELP =
  'I can answer questions on the register: notice deadlines and renewals, obligations, approvals, contract values, the details of one contract and what the documents say. For example:\n' +
  '- Which contracts have a notice deadline in the next 90 days?\n' +
  '- Which obligations are overdue?\n' +
  '- What is waiting for my approval?\n' +
  '- What is our annual supplier spend by legal entity?\n' +
  '- Show C-2026-0001\n' +
  '- Which contracts have a liability clause?';

type Route =
  | { fn: 'text'; words: string[]; contractNo: string | null }
  | { fn: 'read'; contractNo: string }
  | { fn: 'contract'; contractNo: string }
  | { fn: 'obligations'; status: 'open' | 'overdue' | 'done'; mine: boolean; days: number | null }
  | { fn: 'approvals'; mine: boolean }
  | { fn: 'totals'; groupBy: 'entity' | 'department' | 'type' | 'counterparty' | 'owner'; category: Category }
  | { fn: 'find'; notice: number | null; endsWithin: number | null; mine: boolean; counterparty: string | null; category: Category };
type Category = 'Buy' | 'Sell' | null;

function horizon(q: string): number | null {
  const days = /(\d{1,4})\s*(days?|dage?|dagene)\b/i.exec(q);
  if (days) return Number(days[1]);
  const months = /(\d{1,2})\s*(months?|måned(?:er)?)\b/i.exec(q);
  if (months) return Number(months[1]) * 30;
  if (q.includes('quarter') || q.includes('kvartal')) return 90;
  if (q.includes('this year') || q.includes('i år')) return 365;
  if (q.includes('next month') || q.includes('næste måned')) return 60;
  if (q.includes('week') || q.includes('uge')) return 7;
  return null;
}

const STOP = new Set(('the and for with that this what which does contract contracts clause clauses about have has our are any all in of on to is a an or ' +
  'der det den som og med hvad hvilke hvilken står kontrakt kontrakten kontrakter aftale aftalen aftaler klausul klausulen om har vores vi er en et i på til af').split(' '));
const ROUTING = new Set('clause clauses klausul klausuler bestemmelse bestemmelser wording formulering text teksten says står which where show find contains indeholder hvor vis documents dokumenter dokument document'.split(' '));
const TEXT_WORDS = ['clause', 'klausul', 'bestemmelse', 'wording', 'formulering', 'in the text', 'i teksten', 'says about', 'står der', 'hvad står',
  'liability', 'ansvar', 'governing law', 'lovvalg', 'warranty', 'garanti', 'confidential', 'fortrolig', 'penalty', 'konventionalbod',
  'force majeure', 'indemn', 'skadesløs', 'termination for', 'misligholdelse', 'breach'];

/** Search words, as AssistantTools.Terms in the backend. */
export function searchTerms(words: string): string[] {
  return [...new Set(words.toLowerCase().split(/[^\p{L}\p{N}-]+/u).map((w) => w.replace(/^-+|-+$/g, '')).filter((w) => w.length >= 3 && !STOP.has(w)))].slice(0, 8);
}

/** Same rules as RuleBasedAssistantModel.Route in the backend. */
export function routeQuestion(question: string): Route | null {
  const q = question.toLowerCase();
  const any = (...w: string[]) => w.some((x) => q.includes(x));
  const mine = /\b(my|mine|min|mig)\b|\b(for|with|to) me\b|\bpå mig\b/.test(q);
  const no = /\b[Cc]-\d{4}-\d{3,5}\b/.exec(question);
  if (no && any('summar', 'opsummer', 'resum', 'sammenfat')) return { fn: 'read', contractNo: no[0].toUpperCase() };
  if (any(...TEXT_WORDS)) {
    const words = searchTerms(question.replace(/\b[Cc]-\d{4}-\d{3,5}\b/g, ' ')).filter((w) => !ROUTING.has(w));
    if (words.length) return { fn: 'text', words, contractNo: no ? no[0].toUpperCase() : null };
  }
  if (no) return { fn: 'contract', contractNo: no[0].toUpperCase() };
  const withName = /\b(?:with|med|from|fra)\s+([A-ZÆØÅ][\w&.-]*(?:\s+[A-ZÆØÅ][\w&.-]*){0,3})/.exec(question);
  const category: Category = any('customer', 'kunde', 'revenue', 'omsætning', 'sales', 'salg') ? 'Sell' : any('supplier', 'leverandør', 'spend', 'forbrug', 'indkøb') ? 'Buy' : null;
  if (any('obligation', 'forpligtelse', 'task', 'opgave')) {
    const status = any('overdue', 'forfald', 'overskred', 'late', 'for sent') ? 'overdue' : any('done', 'completed', 'udført', 'afsluttet') ? 'done' : 'open';
    return { fn: 'obligations', status, mine, days: horizon(q) };
  }
  if (any('approv', 'godkend')) return { fn: 'approvals', mine };
  if (any('spend', 'value', 'værdi', 'forbrug', 'total', 'sum', 'revenue', 'omsætning', 'how much', 'hvor meget', 'portfolio', 'portefølje')) {
    const groupBy = any('department', 'afdeling') ? 'department' : any('type') ? 'type'
      : any('per supplier', 'by supplier', 'per leverandør', 'per customer', 'by customer', 'per kunde', 'counterpart') ? 'counterparty'
      : any('owner', 'ejer') ? 'owner' : 'entity';
    return { fn: 'totals', groupBy, category };
  }
  const counterparty = withName?.[1]?.trim() ?? null;
  if (any('notice', 'opsig', 'renew', 'forny', 'deadline', 'frist')) return { fn: 'find', notice: horizon(q) ?? 90, endsWithin: null, mine, counterparty, category };
  if (any('expir', 'udløb', 'ends', 'ending', 'slutter', 'end date')) return { fn: 'find', notice: null, endsWithin: horizon(q) ?? 90, mine, counterparty, category };
  if (counterparty || any('contract', 'kontrakt', 'aftale', 'document', 'dokument')) return { fn: 'find', notice: null, endsWithin: null, mine, counterparty, category };
  return null;
}

const dkk = (n: number) => `DKK ${Math.round(n).toLocaleString('en-US')}`;
const plural = (n: number, noun: string) => `${n} ${noun}${n === 1 ? '' : 's'}`;
const day = (iso: string) => {
  const d = new Date(`${iso}T00:00:00Z`);
  return `${d.getUTCDate()} ${d.toLocaleString('en-GB', { month: 'short', timeZone: 'UTC' })} ${d.getUTCFullYear()}`;
};
const cite = (c: { id: string; contractNo: string; title: string; counterparty: string }): AssistantCitation => ({
  contractId: c.id,
  contractNo: c.contractNo,
  title: c.title,
  counterparty: c.counterparty,
});
const live = (c: ContractListItem) => c.status !== 'Expired' && c.status !== 'Terminated';
function line(c: ContractListItem): string {
  const parts = [`${c.contractNo} ${c.title}`];
  if (c.counterparty && !c.title.toLowerCase().includes(c.counterparty.toLowerCase())) parts.push(c.counterparty);
  parts.push(c.entityName);
  parts.push(c.noticeDeadline ? `notice by ${day(c.noticeDeadline)}` : c.endDate ? `ends ${day(c.endDate)}` : 'open-ended');
  if (c.annualValue != null) parts.push(`${dkk(c.annualValueDkk ?? c.annualValue)} a year`);
  return parts.filter(Boolean).join(', ');
}

/** `getApi` is the finished mock API: the assistant answers through its access-filtered calls. */
export function createMockAssistant(today: () => string, getApi: () => Api & { db: Db }, currentUser: () => Pick<Me, 'id' | 'roles'>) {
  let settings: AssistantSettings = { enabled: true, dailyQuestionLimit: 50, roles: [...ALL_ROLES] };
  const asked = new Map<string, number>();
  const key = (me: Pick<Me, 'id'>) => `${me.id}|${today()}`;
  const allowed = (me: Pick<Me, 'roles'>) => me.roles.some((r) => settings.roles.includes(r));
  const remaining = (me: Pick<Me, 'id'>) => (settings.dailyQuestionLimit === 0 ? null : Math.max(0, settings.dailyQuestionLimit - (asked.get(key(me)) ?? 0)));

  /** The version in force of each document of the given contracts (no approval logs). */
  function currentDocuments(db: Db, contractIds: Set<string>): DocumentRec[] {
    const docs = db.documents.filter((d) => contractIds.has(d.contractId) && d.kind !== 'ApprovalLog');
    return docs.filter((d) =>
      d.isCurrent ?? !docs.some((o) => o !== d && o.contractId === d.contractId && (o.seriesId ?? o.name) === (d.seriesId ?? d.name) && o.version > d.version));
  }
  const docLabel = (d: DocumentRec) => `${label(d.kind, d.number, d.title ?? null)} (${d.name}, v${d.version})`;
  const cut = (x: string, n: number) => (x.length <= n ? x : `${x.slice(0, n)}…`);

  async function answer(api: Api & { db: Db }, me: Pick<Me, 'id'>, question: string): Promise<{ text: string; citations: AssistantCitation[] }> {
    const route = routeQuestion(question);
    if (!route) return { text: `I did not understand that question in test mode.\n\n${ASSISTANT_HELP}`, citations: [] };
    const all = (await api.getContracts({ includeEnded: true, pageSize: 200 })).items;
    const t = today();

    if (route.fn === 'text' || route.fn === 'read') {
      const scope = route.contractNo ? all.filter((c) => c.contractNo.toUpperCase() === route.contractNo) : route.fn === 'text' ? all.filter(live) : [];
      if (route.contractNo && !scope.length) return { text: `No contract you can open matches ${route.contractNo}.`, citations: [] };
      const docs = currentDocuments(api.db, new Set(scope.map((c) => c.id)));
      const readable = docs.filter((d) => d.text.trim());
      const noText = docs.length - readable.length;
      const note = noText ? `\n${noText} document${noText === 1 ? ' has' : 's have'} no readable text yet (scans waiting for OCR, or files that are not PDF or Word).` : '';
      const byId = new Map(scope.map((c) => [c.id, c]));
      if (route.fn === 'read') {
        const c = scope[0]!;
        if (!readable.length) return { text: `I have no readable text for ${c.contractNo} yet.${note}`, citations: [cite(c)] };
        return { text: `${c.contractNo} ${c.title}, the documents in force begin:\n${readable.map((d) => `- ${docLabel(d)}: "${cut(d.text, 400)}"`).join('\n')}${note}`, citations: [cite(c)] };
      }
      const hits = readable
        .map((d) => ({ d, score: route.words.filter((w) => d.text.toLowerCase().includes(w)).length }))
        .filter((x) => x.score > 0)
        .sort((a, b) => b.score - a.score)
        .slice(0, 8);
      if (!hits.length) return { text: `I found none of these words (${route.words.join(', ')}) in the ${plural(readable.length, 'document')} I could read.${note}`, citations: [] };
      const passages = hits.map(({ d }) => {
        const lower = d.text.toLowerCase();
        const at = Math.min(...route.words.map((w) => lower.indexOf(w)).filter((i) => i >= 0));
        const start = Math.max(0, at - 120);
        return { d, c: byId.get(d.contractId)!, passage: `${start > 0 ? '…' : ''}${cut(d.text.slice(start), 300)}` };
      });
      const text = `I found these passages (${route.words.join(', ')}):\n${passages.slice(0, 5).map((p) => `- ${p.c.contractNo}, ${docLabel(p.d)}: "${p.passage}"`).join('\n')}${note}`;
      const seen = new Set<string>();
      return { text, citations: passages.map((p) => p.c).filter((c) => !seen.has(c.id) && !!seen.add(c.id)).slice(0, 10).map(cite) };
    }

    if (route.fn === 'contract') {
      const c = all.find((x) => x.contractNo.toUpperCase() === route.contractNo);
      if (!c) return { text: `No contract you can open matches ${route.contractNo}.`, citations: [] };
      const obligations = await api.getObligations(c.id);
      const text = line(c) + (obligations.length ? `\nObligations: ${obligations.map((o) => o.description + (o.dueDate ? ` (due ${day(o.dueDate)})` : '')).join('; ')}.` : '');
      return { text, citations: [cite(c)] };
    }

    if (route.fn === 'obligations') {
      const rows: { o: Awaited<ReturnType<Api['getObligations']>>[number]; c: ContractListItem }[] = [];
      for (const c of all) for (const o of await api.getObligations(c.id)) rows.push({ o, c });
      let list = rows.filter(({ o }) =>
        route.status === 'done' ? o.status === 'Done' : route.status === 'overdue' ? o.status === 'Open' && !!o.dueDate && o.dueDate < t : o.status === 'Open');
      if (route.mine) list = list.filter(({ o }) => o.responsibleId === me.id);
      if (route.days != null) list = list.filter(({ o }) => !!o.dueDate && o.dueDate <= addDays(t, route.days!));
      list.sort((a, b) => (a.o.dueDate ?? '9999').localeCompare(b.o.dueDate ?? '9999'));
      if (!list.length) return { text: `I found no ${route.status} obligations that match, on the contracts you can open.`, citations: [] };
      const text = `I found ${plural(list.length, `${route.status} obligation`)}:\n` +
        list.slice(0, 10).map(({ o, c }) => `- ${o.description}${o.dueDate ? `, due ${day(o.dueDate)}${o.status === 'Open' && o.dueDate < t ? ' (overdue)' : ''}` : ''}, ${o.responsibleName} (${c.contractNo} ${c.counterparty})`).join('\n') +
        (list.length > 10 ? `\n…and ${list.length - 10} more.` : '');
      const seen = new Set<string>();
      return { text, citations: list.map(({ c }) => c).filter((c) => !seen.has(c.id) && !!seen.add(c.id)).slice(0, 10).map(cite) };
    }

    if (route.fn === 'approvals') {
      const waiting = route.mine
        ? (await api.getMyApprovals()).map((a) => ({ c: all.find((x) => x.id === a.contract.id), days: a.waitingDays })).filter((x): x is { c: ContractListItem; days: number } => !!x.c)
        : all.filter((c) => c.status === 'InApproval').map((c) => ({ c, days: 0 }));
      if (!waiting.length) return { text: route.mine ? 'Nothing is waiting for approval with you.' : 'Nothing is waiting for approval on the contracts you can open.', citations: [] };
      const text = `${plural(waiting.length, 'contract')} waiting for approval${route.mine ? ' with you' : ''}:\n` +
        waiting.slice(0, 10).map(({ c, days }) => `- ${c.contractNo} ${c.title}${route.mine ? ` for ${plural(days, 'day')}` : ''}`).join('\n');
      return { text, citations: waiting.slice(0, 10).map(({ c }) => cite(c)) };
    }

    let items = all.filter(live);
    if (route.category) items = items.filter((c) => (c.side ?? 'Buy') === route.category);

    if (route.fn === 'totals') {
      const keyOf = (c: ContractListItem) =>
        route.groupBy === 'department' ? c.departmentName : route.groupBy === 'type' ? c.typeName : route.groupBy === 'counterparty' ? c.counterparty || '(none)' : route.groupBy === 'owner' ? c.ownerName : c.entityName;
      const groups = new Map<string, { count: number; value: number }>();
      for (const c of items) {
        const g = groups.get(keyOf(c)) ?? { count: 0, value: 0 };
        g.count++;
        g.value += c.annualValueDkk ?? c.annualValue ?? 0;
        groups.set(keyOf(c), g);
      }
      const sorted = [...groups.entries()].sort((a, b) => b[1].value - a[1].value);
      const total = sorted.reduce((s, [, g]) => s + g.value, 0);
      if (!items.length) return { text: 'I found no contracts that match, among the contracts you can open.', citations: [] };
      const label = { entity: 'legal entity', department: 'department', type: 'contract type', counterparty: 'counterparty', owner: 'document owner' }[route.groupBy];
      const text = `${plural(items.length, 'contract')}, annual value ${dkk(total)} in total, by ${label}:\n` +
        sorted.slice(0, 10).map(([name, g]) => `- ${name}: ${dkk(g.value)} a year (${plural(g.count, 'contract')})`).join('\n');
      const top = [...items].sort((a, b) => (b.annualValueDkk ?? 0) - (a.annualValueDkk ?? 0)).slice(0, 10);
      return { text, citations: top.map(cite) };
    }

    if (route.counterparty) items = items.filter((c) => c.counterparty.toLowerCase().includes(route.counterparty!.toLowerCase()));
    if (route.mine) items = items.filter((c) => c.ownerId === me.id);
    if (route.notice != null) {
      const until = addDays(t, route.notice);
      items = items.filter((c) => !!c.noticeDeadline && c.noticeDeadline >= t && c.noticeDeadline <= until)
        .sort((a, b) => (a.noticeDeadline ?? '').localeCompare(b.noticeDeadline ?? ''));
    } else if (route.endsWithin != null) {
      const until = addDays(t, route.endsWithin);
      items = items.filter((c) => !!c.endDate && c.endDate <= until).sort((a, b) => (a.endDate ?? '').localeCompare(b.endDate ?? ''));
    }
    if (!items.length) return { text: 'I found no contracts that match, among the contracts you can open.', citations: [] };
    const value = items.reduce((s, c) => s + (c.annualValueDkk ?? c.annualValue ?? 0), 0);
    const text = `I found ${plural(items.length, 'contract')} (annual value ${dkk(value)}).\n` +
      items.slice(0, 10).map((c) => `- ${line(c)}`).join('\n') + (items.length > 10 ? `\n…and ${items.length - 10} more.` : '');
    return { text, citations: items.slice(0, 10).map(cite) };
  }

  const requireAdmin = () => {
    if (!currentUser().roles.includes('Admin')) throw forbidden('Only administrators can open Settings.');
  };

  const top: Pick<Api, 'getAssistantStatus' | 'askAssistant'> = {
    getAssistantStatus: async () => {
      const me = currentUser();
      return { enabled: settings.enabled, allowed: allowed(me), dailyQuestionLimit: settings.dailyQuestionLimit, remainingToday: remaining(me), provider: ASSISTANT_TEST_PROVIDER };
    },
    askAssistant: async (messages: AssistantChatMessage[]): Promise<AssistantAnswer> => {
      const api = getApi();
      const me = currentUser();
      if (!settings.enabled) throw problem(400, 'Feature turned off', 'The assistant is turned off. An administrator can turn it on in Settings > AI assistant.', undefined, 'urn:dafa:problem:feature-off');
      if (!allowed(me)) throw forbidden('The assistant is not turned on for your role.');
      const last = messages[messages.length - 1];
      if (!last || last.role !== 'user' || !last.content.trim()) throw invalidFields({ messages: ['Ask a question.'] });
      if (last.content.length > 2000) throw invalidFields({ messages: ['Keep the question under 2000 characters.'] });
      if (remaining(me) === 0) throw problem(429, 'Daily limit reached', `You have asked ${settings.dailyQuestionLimit} questions today, which is the daily limit. It resets at midnight (UTC).`);
      const result = await answer(api, me, last.content);
      asked.set(key(me), (asked.get(key(me)) ?? 0) + 1);
      return { answer: result.text, citations: result.citations, remainingToday: remaining(me), provider: ASSISTANT_TEST_PROVIDER };
    },
  };

  const admin: Pick<Api['admin'], 'getAssistantSettings' | 'updateAssistantSettings'> = {
    getAssistantSettings: async () => (requireAdmin(), structuredClone(settings)),
    updateAssistantSettings: async (input: AssistantSettings) => {
      requireAdmin();
      if (!Number.isInteger(input.dailyQuestionLimit) || input.dailyQuestionLimit < 0 || input.dailyQuestionLimit > 1000)
        throw invalidFields({ dailyQuestionLimit: ['The daily limit must be between 0 (no limit) and 1000.'] });
      settings = { enabled: input.enabled, dailyQuestionLimit: input.dailyQuestionLimit, roles: ALL_ROLES.filter((r) => input.roles.includes(r)) };
      return structuredClone(settings);
    },
  };

  return { top, admin };
}
