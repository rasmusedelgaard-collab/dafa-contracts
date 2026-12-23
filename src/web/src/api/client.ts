import { ApiError, type Api } from './api';
import type {
  ContractFilter,
  ContractQuery,
  ImportKind,
  JobKey,
  GetContractOptions,
  TemplateInput,
  DocumentKind,
  UploadDocumentOptions,
  FileDownload,
  Id,
  ProblemDetails,
} from './types';

const BASE = '/api';

type QueryValue = string | number | boolean | null | undefined;

/**
 * Query string. Arrays repeat the key (`entityId=a&entityId=b`); the `cf` object becomes
 * `cf.<key>=<value>` (release 3 contract filter).
 */
export function qs(params?: object): string {
  if (!params) return '';
  const sp = new URLSearchParams();
  const add = (k: string, v: QueryValue) => {
    if (v !== undefined && v !== null && v !== '') sp.append(k, String(v));
  };
  for (const [k, v] of Object.entries(params as Record<string, unknown>)) {
    if (Array.isArray(v)) for (const x of v) add(k, x as QueryValue);
    else if (k === 'cf' && v && typeof v === 'object') for (const [ck, cv] of Object.entries(v as Record<string, QueryValue | QueryValue[]>)) for (const x of Array.isArray(cv) ? cv : [cv]) add(`cf.${ck}`, x);
    else add(k, v as QueryValue);
  }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

async function toProblem(res: Response): Promise<ProblemDetails> {
  const fallback: ProblemDetails = { title: res.statusText || 'Request failed', status: res.status };
  const type = res.headers.get('content-type') ?? '';
  if (!type.includes('json')) return fallback;
  try {
    const body = (await res.json()) as Partial<ProblemDetails>;
    return { ...fallback, ...body, status: res.status, title: body.title ?? fallback.title };
  } catch {
    return fallback;
  }
}

async function send(path: string, init?: RequestInit): Promise<Response> {
  let res: Response;
  try {
    res = await fetch(`${BASE}/${path}`, {
      credentials: 'include',
      ...init,
      // The API rejects state-changing requests without this header (CSRF protection).
      headers: { Accept: 'application/json', 'X-Requested-With': 'dafa-contracts', ...init?.headers },
    });
  } catch {
    throw new ApiError({ title: 'Network error', status: 0, detail: 'The server could not be reached.' });
  }
  if (!res.ok) throw new ApiError(await toProblem(res));
  return res;
}

async function json<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await send(path, init);
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

const get = <T>(path: string) => json<T>(path);
const del = (path: string) => json<void>(path, { method: 'DELETE' });

function withBody<T>(method: 'POST' | 'PUT', path: string, body?: unknown): Promise<T> {
  return json<T>(path, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
}
const post = <T>(path: string, body?: unknown) => withBody<T>('POST', path, body);
const put = <T>(path: string, body?: unknown) => withBody<T>('PUT', path, body);

function fileNameFrom(res: Response, fallback: string): string {
  const cd = res.headers.get('content-disposition') ?? '';
  const star = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(cd);
  if (star?.[1]) {
    try {
      return decodeURIComponent(star[1].trim().replace(/^"|"$/g, ''));
    } catch {
      /* fall through */
    }
  }
  const plain = /filename="?([^";]+)"?/i.exec(cd);
  return plain?.[1]?.trim() ?? fallback;
}

/** With a body the file is asked for with POST. */
async function download(path: string, fallbackName: string, body?: unknown): Promise<FileDownload> {
  const res = await send(path, body === undefined ? { headers: { Accept: '*/*' } } : { method: 'POST', headers: { Accept: '*/*', 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  return { blob: await res.blob(), fileName: fileNameFrom(res, fallbackName) };
}

function multipart<T>(path: string, file: File, extra?: Record<string, string | string[]>): Promise<T> {
  const form = new FormData();
  form.append('file', file, file.name);
  for (const [k, v] of Object.entries(extra ?? {})) for (const x of Array.isArray(v) ? v : [v]) form.append(k, x);
  return json<T>(path, { method: 'POST', body: form });
}

/** CRUD helper for the admin collections. */
function crud<T, TInput>(path: string) {
  return {
    list: () => get<T[]>(path),
    create: (input: TInput) => post<T>(path, input),
    update: (id: Id, input: TInput) => put<T>(`${path}/${id}`, input),
    remove: (id: Id) => del(`${path}/${id}`),
  };
}

/**
 * `admin/users`: "no home legal entity" is sent as an empty string, never as JSON null. The API
 * reads `entityId` as a raw JSON value (omitted = unchanged, "" or null = cleared, a string = the
 * id); the empty string is the form that cannot be refused by the JSON binding of that field.
 */
export function userBody(input: unknown): unknown {
  if (!input || typeof input !== 'object' || !('entityId' in input)) return input;
  const entityId = (input as { entityId?: unknown }).entityId;
  return entityId === null ? { ...input, entityId: '' } : input;
}

export function createHttpApi(): Api {
  const rules = crud('admin/approval-rules');
  const retention = crud('admin/retention-rules');
  const departments = crud('admin/departments');
  const types = crud('admin/contract-types');
  const templates = crud('admin/templates');

  // The generic helper is untyped on purpose; the Api interface types every method.
  const api = {
    getMe: () => get('me'),
    getLookups: () => get('lookups'),
    getSuppliers: (q?: string) => get(`suppliers${qs({ q })}`),
    getHome: (scope?: Id[]) => get(`home${qs({ entityId: scope })}`),
    search: (q: string, scope?: Id[]) => get(`search${qs({ q, entityId: scope })}`),
    getReminderSettings: () => get('reminder-settings'),

    getContracts: (query?: ContractQuery) => get(`contracts${qs(query)}`),
    exportContracts: (query?: ContractQuery) => download(`contracts/export${qs(query)}`, 'contracts.csv'),
    getContract: (id: Id, options?: GetContractOptions) => get(`contracts/${id}${qs({ peek: options?.peek ? true : undefined })}`),
    createContract: (input: unknown) => post('contracts', input),
    updateContract: (id: Id, input: unknown) => put(`contracts/${id}`, input),
    submitContract: (id: Id, input?: unknown) => post(`contracts/${id}/submit`, input),
    checkStandard: (input: unknown) => post('contracts/standard-check', input),
    signContract: (id: Id, input: unknown) => post(`contracts/${id}/sign`, input),
    decideRenewal: (id: Id, input: unknown) => post(`contracts/${id}/renewal-decision`, input),

    uploadDocument: (contractId: Id, file: File, kind: DocumentKind, options?: UploadDocumentOptions) => {
      const extra: Record<string, string> = { kind };
      for (const [k, v] of Object.entries(options ?? {})) if (v !== undefined && v !== null && v !== '') extra[k] = String(v);
      return multipart(`contracts/${contractId}/documents`, file, extra);
    },
    getDocumentContent: (documentId: Id) => download(`documents/${documentId}/content`, 'document'),
    getDocumentSets: (contractId: Id) => get(`contracts/${contractId}/document-sets`),
    getValidDocuments: (contractId: Id, asAt: string) => get(`contracts/${contractId}/documents/valid${qs({ asAt })}`),

    getObligations: (contractId: Id) => get(`contracts/${contractId}/obligations`),
    createObligation: (contractId: Id, input: unknown) => post(`contracts/${contractId}/obligations`, input),
    updateObligation: (id: Id, input: unknown) => put(`obligations/${id}`, input),
    deleteObligation: (id: Id) => del(`obligations/${id}`),
    completeObligation: (id: Id, note?: string | null) => post(`obligations/${id}/complete`, note ? { note } : undefined),
    getObligationHistory: (id: Id) => get(`obligations/${id}/history`),
    getObligationList: (query: object, scope?: Id[]) => get(`obligations${qs({ ...query, entityId: scope })}`),
    completeObligations: (ids: Id[], note?: string | null) => post('obligations/complete', { ids, note: note || null }),
    reassignObligations: (ids: Id[], responsibleId: Id) => post('obligations/reassign', { ids, responsibleId }),

    createLink: (contractId: Id, input: unknown) => post(`contracts/${contractId}/links`, input),
    deleteLink: (id: Id) => del(`links/${id}`),

    extract: (file: File) => multipart('intake/extract', file),
    listUploadBatches: () => get('intake/batches'),
    createUploadBatch: () => post('intake/batches'),
    getUploadBatch: (id: Id) => get(`intake/batches/${id}`),
    addUploadBatchFile: (id: Id, file: File) => multipart(`intake/batches/${id}/files`, file),
    removeUploadBatchFile: (id: Id, uploadId: Id) => del(`intake/batches/${id}/files/${uploadId}`),
    saveUploadBatchState: (id: Id, state: unknown) => put(`intake/batches/${id}/state`, { state }),
    deleteUploadBatch: (id: Id) => del(`intake/batches/${id}`),
    getTemplates: () => get('templates'),
    fromTemplate: (input: unknown) => post('intake/from-template', input),

    getMyApprovals: (scope?: Id[]) => get(`approvals/mine${qs({ entityId: scope })}`),
    decideApprovalStep: (stepId: Id, input: unknown) => post(`approvals/steps/${stepId}/decision`, input),
    delegateApprovalStep: (stepId: Id, userId: Id) => post(`approvals/steps/${stepId}/delegate`, { userId }),
    previewApproval: (query: object) => get(`approvals/preview${qs(query)}`),

    getRenewals: (months = 12, scope?: Id[]) => get(`renewals${qs({ months, entityId: scope })}`),
    getOverview: (scope?: Id[]) => get(`overview${qs({ entityId: scope })}`),

    getAppConfig: () => get('app-config'),
    getOverviewAnalytics: (filter: ContractFilter, ddThresholdDkk?: number) => get(`overview/analytics${qs({ ...filter, ddThresholdDkk })}`),
    searchFull: (query: object) => get(`search/full${qs(query)}`),
    getPerson: (id: Id) => get(`people/${id}`),
    getCounterparty: (id: Id) => get(`counterparties/${id}`),
    getCounterpartyByExternalId: (externalId: string) => get(`counterparties/by-external-id/${encodeURIComponent(externalId)}`),
    getCounterpartyByErpCustomerNo: (customerNo: string) => get(`counterparties/by-erp-customer-no/${encodeURIComponent(customerNo)}`),
    getCounterparties: (q?: string) => get(`counterparties${qs({ q })}`),
    getTags: () => get('tags'),
    setContractTags: (id: Id, tagIds: Id[]) => put(`contracts/${id}/tags`, { tagIds }),
    watchContract: (id: Id) => put(`contracts/${id}/watch`),
    unwatchContract: (id: Id) => del(`contracts/${id}/watch`),
    getWatching: () => get('watching'),
    getComments: (id: Id) => get(`contracts/${id}/comments`),
    addComment: (id: Id, input: unknown) => post(`contracts/${id}/comments`, input),
    updateComment: (id: Id, input: unknown) => put(`comments/${id}`, input),
    deleteComment: (id: Id) => del(`comments/${id}`),
    getNotifications: (query?: object) => get(`notifications${qs(query)}`),
    getUnreadCount: () => get('notifications/unread-count'),
    markNotificationRead: (id: Id) => post(`notifications/${id}/read`),
    markAllNotificationsRead: () => post('notifications/read-all'),
    getPreferences: () => get('me/preferences'),
    updatePreferences: (input: unknown) => put('me/preferences', input),
    getContractVersions: (id: Id) => get(`contracts/${id}/versions`),
    compareContract: (id: Id, from: string, to: string) => get(`contracts/${id}/compare${qs({ from, to })}`),
    bulk: (input: unknown) => post('contracts/bulk', input),
    getViews: () => get('views'),
    createView: (input: unknown) => post('views', input),
    updateView: (id: Id, input: unknown) => put(`views/${id}`, input),
    deleteView: (id: Id) => del(`views/${id}`),
    createDataRoomExport: (input: unknown) => post('data-room/exports', input),
    estimateDataRoomExport: (input: unknown) => post('data-room/estimate', input),
    getDataRoomExports: () => get('data-room/exports'),
    getDataRoomExport: (id: Id) => get(`data-room/exports/${id}`),
    getDataRoomContent: (id: Id) => download(`data-room/exports/${id}/content`, 'data-room.zip'),

    // Release 4
    getDistinct: (column: string, filter: object, q?: string, limit?: number) => get(`contracts/distinct${qs({ ...filter, column, q, limit })}`),
    searchPeople: (query: object) => get(`people${qs(query)}`),
    createCounterpartyQuick: (input: unknown) => post('counterparties', input),
    getTemplateCategories: () => get('template-categories'),
    getTemplatePreview: (id: Id) => get(`templates/${id}/preview`),
    getTemplatePreviewDocument: (id: Id) => download(`templates/${id}/preview/document`, 'template.docx'),
    getBranding: () => get('branding'),
    assetUrl: (path: string) => (/^(https?:|data:|blob:|\/)/.test(path) ? path : `${BASE}/${path}`),
    getSignaturePermissions: (contractId: Id) => get(`contracts/${contractId}/signature-permissions`),
    getSignatureRequests: (contractId: Id) => get(`contracts/${contractId}/signature-requests`),
    createSignatureRequest: (contractId: Id, input: unknown) => post(`contracts/${contractId}/signature-requests`, input),
    resendSignatureRequest: (id: Id) => post(`signature-requests/${id}/resend`),
    cancelSignatureRequest: (id: Id) => post(`signature-requests/${id}/cancel`),
    simulateSignature: (id: Id, input: unknown) => post(`signature-requests/${id}/simulate`, input),

    // Release 5
    getCover: (query?: object) => get(`cover${qs(query)}`),
    getTeamCover: () => get('cover/team'),
    createCover: (input: unknown) => post('cover', input),
    updateCover: (id: Id, input: unknown) => put(`cover/${id}`, input),
    deleteCover: (id: Id) => del(`cover/${id}`),
    deleteContract: (id: Id) => del(`contracts/${id}`),
    getTemplateFields: () => get('template-fields'),
    getAssistantStatus: () => get('assistant/status'),
    askAssistant: (messages: unknown) => post('assistant/ask', { messages }),

    admin: {
      getApprovalRules: rules.list,
      createApprovalRule: rules.create,
      updateApprovalRule: rules.update,
      deleteApprovalRule: rules.remove,
      getApproverRoles: () => get('admin/approver-roles'),
      createApproverRole: (input: unknown) => post('admin/approver-roles', input),
      updateApproverRole: (id: Id, input: unknown) => put(`admin/approver-roles/${id}`, input),
      deleteApproverRole: (id: Id) => del(`admin/approver-roles/${id}`),
      addApproverRoleHolder: (roleId: Id, input: unknown) => post(`admin/approver-roles/${roleId}/holders`, input),
      removeApproverRoleHolder: (roleId: Id, holderId: Id) => json(`admin/approver-roles/${roleId}/holders/${holderId}`, { method: 'DELETE' }),
      addApproverRoleGroup: (roleId: Id, input: unknown) => post(`admin/approver-roles/${roleId}/groups`, input),
      removeApproverRoleGroup: (roleId: Id, mappingId: Id) => json(`admin/approver-roles/${roleId}/groups/${mappingId}`, { method: 'DELETE' }),
      getAssistantSettings: () => get('admin/assistant-settings'),
      updateAssistantSettings: (input: unknown) => put('admin/assistant-settings', input),
      getRetentionRules: retention.list,
      createRetentionRule: retention.create,
      updateRetentionRule: retention.update,
      deleteRetentionRule: retention.remove,
      getDepartments: departments.list,
      createDepartment: departments.create,
      updateDepartment: departments.update,
      deleteDepartment: departments.remove,
      getContractTypes: types.list,
      createContractType: types.create,
      updateContractType: types.update,
      deleteContractType: types.remove,
      getTemplates: templates.list,
      createTemplate: (input: TemplateInput, file: File) =>
        multipart('admin/templates', file, {
          name: input.name,
          description: input.description,
          ...(input.typeId ? { typeId: input.typeId } : {}),
          ...(input.categoryId ? { categoryId: input.categoryId } : {}),
          ...(input.typeIds?.length ? { typeIds: input.typeIds } : {}),
          ...(input.language ? { language: input.language } : {}),
        }),
      getTemplateContent: (id: Id) => download(`admin/templates/${id}/content`, 'template.docx'),
      updateTemplate: templates.update,
      deleteTemplate: templates.remove,
      getReminderSettings: () => get('admin/reminder-settings'),
      updateReminderSettings: (input: unknown) => put('admin/reminder-settings', input),
      getAudit: (query?: object) => get(`admin/audit${qs(query)}`),
      getOutbox: () => get('admin/outbox'),
      runJobs: () => post('admin/jobs/run'),
      getHolidayCover: () => get('admin/holiday-cover'),

      updateDepartmentV3: departments.update,
      updateContractTypeV3: types.update,
      getContractTypeUsage: (id: Id) => get(`admin/contract-types/${id}/usage`),
      moveContractType: (id: Id, input: unknown) => post(`admin/contract-types/${id}/move`, input),

      getCounterparties: (query?: object) => get(`admin/counterparties${qs(query)}`),
      createCounterparty: (input: unknown) => post('admin/counterparties', input),
      updateCounterparty: (id: Id, input: unknown) => put(`admin/counterparties/${id}`, input),
      getCounterpartyDuplicates: () => get('admin/counterparties/duplicates'),
      mergeCounterparties: (input: unknown) => post('admin/counterparties/merge', input),

      getImportFields: (kind: ImportKind) => get(`admin/imports/${kind}/fields`),
      uploadImport: (kind: ImportKind, file: File) => multipart(`admin/imports/${kind}/upload`, file),
      previewImport: (sessionId: Id, input: unknown) => post(`admin/imports/sessions/${sessionId}/preview`, input),
      runImport: (sessionId: Id, input: unknown) => post(`admin/imports/sessions/${sessionId}/run`, input),
      getImportHistory: (kind?: ImportKind) => get(`admin/imports/history${qs({ kind })}`),
      getImportTemplate: (kind: ImportKind) => download(`admin/imports/${kind}/template`, `${kind}-import.csv`),

      getSyncConnections: () => get('admin/sync-connections'),
      getSyncSources: () => get('admin/sync-sources'),
      createSyncSource: (input: unknown) => post('admin/sync-sources', input),
      updateSyncSource: (id: Id, input: unknown) => put(`admin/sync-sources/${id}`, input),
      deleteSyncSource: (id: Id) => del(`admin/sync-sources/${id}`),
      testSyncSource: (input: unknown) => post('admin/sync-sources/test', input),
      runSyncSource: (id: Id) => post(`admin/sync-sources/${id}/run`),
      getSyncRuns: (id: Id) => get(`admin/sync-sources/${id}/runs`),

      getCustomFields: () => get('admin/custom-fields'),
      createCustomField: (input: unknown) => post('admin/custom-fields', input),
      updateCustomField: (id: Id, input: unknown) => put(`admin/custom-fields/${id}`, input),
      deleteCustomField: (id: Id) => del(`admin/custom-fields/${id}`),
      reorderCustomFields: (ids: Id[]) => put('admin/custom-fields/order', { ids }),

      getFieldRules: () => get('admin/field-rules'),
      updateFieldRules: (input: unknown) => put('admin/field-rules', input),

      getEntities: () => get('admin/entities'),
      createEntity: (input: unknown) => post('admin/entities', input),
      updateEntity: (id: Id, input: unknown) => put(`admin/entities/${id}`, input),
      deleteEntity: (id: Id) => del(`admin/entities/${id}`),

      getCurrencies: () => get('admin/currencies'),
      updateCurrencies: (input: unknown) => put('admin/currencies', input),

      getTags: () => get('admin/tags'),
      createTag: (input: unknown) => post('admin/tags', input),
      updateTag: (id: Id, input: unknown) => put(`admin/tags/${id}`, input),
      deleteTag: (id: Id) => del(`admin/tags/${id}`),

      getDataControl: () => get('admin/data-control'),
      exportDataControl: (ids: Id[]) => download('admin/data-control/export', 'dafa-data-control.csv', { ids }),
      askOwnerToFollowUp: (contractId: Id, input: unknown) => post(`admin/data-control/${contractId}/follow-up`, input),
      getStandardRules: () => get('admin/standard-rules'),
      createStandardRule: (input: unknown) => post('admin/standard-rules', input),
      updateStandardRule: (id: Id, input: unknown) => put(`admin/standard-rules/${id}`, input),
      deleteStandardRule: (id: Id) => del(`admin/standard-rules/${id}`),
      getPaymentTerms: () => get('admin/payment-terms'),
      createPaymentTerm: (input: unknown) => post('admin/payment-terms', input),
      updatePaymentTerm: (id: Id, input: unknown) => put(`admin/payment-terms/${id}`, input),
      deletePaymentTerm: (id: Id) => del(`admin/payment-terms/${id}`),

      getUsers: (query?: object) => get(`admin/users${qs(query)}`),
      createUser: (input: unknown) => post('admin/users', userBody(input)),
      updateUser: (id: Id, input: unknown) => put(`admin/users/${id}`, userBody(input)),
      getEffectiveAccess: (userId: Id, query?: object) => get(`admin/users/${userId}/effective-access${qs(query)}`),
      previewReassign: (input: unknown) => post('admin/reassign/preview', input),
      reassign: (input: unknown) => post('admin/reassign', input),

      getNotificationSettings: () => get('admin/notification-settings'),
      updateNotificationSettings: (input: unknown) => put('admin/notification-settings', input),
      previewNotificationTemplate: (input: unknown) => post('admin/notification-settings/preview', input),

      getJobs: () => get('admin/jobs'),
      updateJobSchedule: (key: JobKey, schedule: unknown) => put(`admin/jobs/${key}`, { schedule }),
      runJob: (key: JobKey) => post(`admin/jobs/${key}/run`),

      getAppSettings: () => get('admin/app-settings'),
      updateAppSettings: (input: unknown) => put('admin/app-settings', input),

      // Release 4
      getTemplateCategories: () => get('admin/template-categories'),
      createTemplateCategory: (input: unknown) => post('admin/template-categories', input),
      updateTemplateCategory: (id: Id, input: unknown) => put(`admin/template-categories/${id}`, input),
      deleteTemplateCategory: (id: Id) => del(`admin/template-categories/${id}`),
      orderTemplateCategories: (ids: Id[]) => put('admin/template-categories/order', { ids }),
      uploadLogo: (variant: string, file: File) => multipart(`admin/branding/logo${qs({ variant })}`, file),
      deleteLogo: (variant: string) => json(`admin/branding/logo${qs({ variant })}`, { method: 'DELETE' }),
      getDepartmentsV4: () => get('admin/departments'),
      updateDepartmentV4: (id: Id, input: unknown) => put(`admin/departments/${id}`, input),
      testEntityLink: (id: Id) => post(`admin/entities/${id}/test-link`),
      testDepartmentLink: (id: Id) => post(`admin/departments/${id}/test-link`),
      getAccessMapping: () => get('admin/access-mapping'),
      getESignSettings: () => get('admin/esign-settings'),
      updateESignSettings: (input: unknown) => put('admin/esign-settings', input),
      getStorageHealth: () => get('admin/storage/health'),
      getReconciliation: () => get('admin/storage/reconciliation'),
      runReconciliation: () => post('admin/storage/reconciliation/run'),

      // Release 5
      getAuditFacets: () => get('admin/audit/facets'),
      exportAudit: (query?: object) => download(`admin/audit/export${qs({ ...query, page: undefined })}`, 'audit-log.csv'),
      getOutboxMessages: (query?: object) => get(`admin/outbox/messages${qs(query)}`),
      getOutboxMessage: (id: Id) => get(`admin/outbox/messages/${id}`),
      resendOutboxMessage: (id: Id) => post(`admin/outbox/messages/${id}/resend`),
    },

    getDevConfig: () => get('dev/config'),
    getDevUsers: (accessCode?: string) => json('dev/users', accessCode ? { headers: { 'X-Dev-Access-Code': accessCode } } : undefined),
    devLogin: (userId: Id, accessCode?: string) => post('dev/login', accessCode ? { userId, accessCode } : { userId }),
    logout: () => post('auth/logout'),
  };
  return api as Api;
}
