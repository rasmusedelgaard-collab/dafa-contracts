# DAFA Contracts — API contract, release 5

Status: **frontend proposal, written before implementation**, for the backend engineer working in
parallel. The TypeScript types in `src/web/src/api/types.ts` (section "Release 5") are the
normative JSON shapes; the `Api` interface (`api.ts`) and the fetch client (`client.ts`) show the
exact routes and parameter names the frontend sends. This file adds the rules. Mismatches go to
`docs/STATUS.md`, deviations to `docs/DECISIONS.md`.

Everything in `CONTRACT_V3.md` and `CONTRACT_V4.md` stays valid (JSON camelCase, dates
`yyyy-MM-dd`, timestamps ISO 8601 UTC, enums as strings, RFC 7807 problems, 400 with
`errors: { field: [message] }`, paging `page` from 1 and `pageSize`, access filter, audit).
Release 5 only **adds** routes, parameters and fields, with the exceptions marked **(change)**.
Every new field is additive; the frontend tolerates its absence on older rows where noted.

Problem types used below (all exist already): `urn:dafa:problem:not-permitted` (403, `detail` is
a sentence the UI shows), 400 with `errors` (the field key carries the sentence), 404, and the 409
family (`invalid-state`, `duplicate`, `in-use`). New: **`urn:dafa:problem:cover-overlap`** (409,
§2) and **`urn:dafa:problem:not-draft`** (409, §4).

---

## 1. Notification channels: Teams removed (owner item 1)

The UI shows two channels only: **E-mail** and **In the app**.

- `NotificationChannel` on the wire stays `'Email' | 'Teams' | 'InApp'` for input compatibility,
  but **(change)** the API never returns `Teams`:
  - `GET admin/notification-settings`: `events[].channels` contains only `Email` and/or `InApp`.
  - `PUT admin/notification-settings`: a `Teams` entry in `channels` is accepted and dropped
    (no 400). An event may end up with an empty channel list (= sends nothing).
  - `GET me/preferences`: `events[].teams` is always `false`. `PUT me/preferences`: `teams` is
    optional and ignored (the frontend sends `false`).
- No Teams message is produced or stored. Outbox routes (§6) return only e-mail rows; rows stored
  earlier with channel `Teams` are left out of the list.
- "Select all / Clear all" in My settings is pure frontend: it sets `email` / `inApp` for every
  event **the administrator allows on that channel**. To know that, `UserPreferences.events[]`
  gains two read-only fields:
  - `emailAllowed: boolean`, `inAppAllowed: boolean` — the admin setting has the event enabled
    and that channel on. `PUT me/preferences` ignores both and stores `email`/`inApp` as `false`
    for a channel that is not allowed (it already cannot be turned on; now it is explicit).
  When the fields are absent the frontend treats every cell as allowed.

## 2. Vacation cover (owner item 2)

Replaces the admin-only list `GET|PUT admin/holiday-cover` for the UI. **The two admin routes
stay** (same behaviour) so nothing else breaks, but the frontend no longer calls the PUT.
The stored table is still `HolidayCover`; new columns: `note`, `createdById`, `createdAt`.
Approval rerouting is unchanged: a step for user U created or pending while an active cover
(`from <= today <= to`) exists goes to the deputy — **only when the deputy may approve** (below).

### Types
```ts
type CoverState = 'Current' | 'Upcoming' | 'Past';   // by today's date (server, Europe/Copenhagen date)
interface Cover {
  id: Id;
  userId: Id; userName: string;          // the person who is away
  deputyId: Id; deputyName: string;
  from: string; to: string;              // yyyy-MM-dd, inclusive
  note: string | null;                   // max 200
  state: CoverState;
  deputyCanApprove: boolean;             // deputy is active and has role Approver or Admin (now)
  deputyIsActive: boolean;
  createdById: Id | null; createdByName: string | null; createdAt: string | null;
  canEdit: boolean;                      // for the caller, per the permission rule
}
interface CoverInput { userId: Id; deputyId: Id; from: string; to: string; note?: string | null }
interface CoverQuery { scope?: 'mine' | 'team' | 'all'; includePast?: boolean }
interface TeamCoverPerson {
  userId: Id; name: string; initials: string; email: string; title: string | null;
  departmentIds: Id[]; departmentNames: string[]; entityName: string | null;
  isApprover: boolean;                   // role Approver or Admin: this person's approvals are what cover reroutes
  covers: Cover[];                       // current and upcoming, by `from`
}
interface TeamCover {
  /** What the caller manages, for the page heading. */
  departments: NamedRef[]; entities: NamedRef[]; all: boolean;
  people: TeamCoverPerson[];             // active users the caller may set cover for, EXCLUDING the caller; by name
}
```

### Who may manage whose cover (`canManage(caller, userId)`)
1. **Self**: every signed-in user for `userId == caller.id`.
2. **Department head**: `UserDepartment.IsHead` for a department D → every active user who is a
   member of D.
3. **Entity manager**: `managedEntityIds` contains E → every active user whose home legal entity
   (`AppUser.entityId`, release 4) is E.
4. **Admin**: everyone.
Group management alone gives no cover right. Otherwise 403 `not-permitted`
("You can only set cover for yourself or for people in your own department.").

`Me` gains: `headOfDepartmentIds: Id[]` and `canManageTeamCover: boolean` (rule 2, 3 or 4 holds
for at least one other user; Admin → true). `POST dev/login` returns the same complete `Me` as
`GET me` (the frontend uses the login answer as `me` after a user switch), so both carry these
fields.

### Routes
| Route | Who | Result |
|---|---|---|
| `GET cover?scope=mine\|team\|all&includePast=` | any | `Cover[]`. `mine` (default): covers where the caller is away **or** is the deputy. `team`: covers of every user the caller may manage (incl. own). `all`: Admin only (403 otherwise). `includePast` default false (only `Current`, `Upcoming`). Sorted by `from`, then `userName`. |
| `GET cover/team` | `canManageTeamCover` (else 403) | `TeamCover` |
| `POST cover` | `canManage(userId)` | 201 `Cover` |
| `PUT cover/{id}` | `canManage(existing.userId)` and `canManage(input.userId)` | `Cover`. `userId` cannot be changed (400 `userId`). |
| `DELETE cover/{id}` | `canManage(existing.userId)` | 204 ("Cancel cover"). Past covers can be deleted too. |

### Validation (400 `errors`, key = field; first message shown by the UI)
- `userId`: exists and is active — "Choose an active user".
- `deputyId`: exists and **is active** — "The deputy must be an active user"; not the same as
  `userId` — "A person cannot cover for themselves".
- `from`, `to`: valid dates; `to >= from` (`to`: "The end date must be on or after the start
  date"); `to >= today` on create and when changed on update (`to`: "The period has already
  ended"); max length 366 days (`to`).
- `note`: max 200.
- **Overlap**: another cover of the same `userId` whose period intersects `[from, to]`
  (inclusive; the cover being updated is excluded) → **409 `urn:dafa:problem:cover-overlap`**,
  `detail` "Anna Holm already has cover from 2026-12-20 to 2027-01-03." and extension
  `existingId`.
- A deputy who cannot approve is **not** an error: the cover is saved with
  `deputyCanApprove: false`; the UI warns "… cannot approve. Approvals will not be rerouted."
  The backend then does **not** reroute approval steps to that deputy (the step stays with the
  absent approver / the existing fallback), and reminders are unaffected.
- A chain is not followed (deputy who is away themselves): at most one hop, as today.

Audit: `cover.created`, `cover.updated`, `cover.deleted` with `changes` (§5: user, deputy, from,
to, note). Notification: none new (optional later).

## 3. Shared views (owner item 8)

`SavedView` already has `ownerId`, `ownerName` (the creator) and `canEdit`. **(change, rule made
strict)**:
- `canEdit` = caller is the creator, **or** caller is Admin and `scope == 'Shared'`.
- `PUT views/{id}` and `DELETE views/{id}` on a view where `canEdit` is false →
  **403 `not-permitted`**, `detail` "Only {ownerName} or an administrator can change this shared
  view." (A personal view of someone else is not visible: 404 as today.)
- Making a view shared (`scope: 'Shared'`) is still allowed for every user on their own views.
- `SavedView` gains `createdAt: string` (optional for the frontend). `ownerName` must be filled
  for shared views (inactive creators keep their name).
- Audit: `view.created|updated|deleted` for shared views only.

## 4. Drafts on My work (owner item 7)

- `ContractListItem` and `ContractDetail` gain `createdById: Id | null`,
  `createdByName: string | null` (null on rows older than the column when it cannot be
  back-filled from the `contract.created` audit event; please back-fill where possible).
- `ContractView` gains **`myDrafts`**: `GET contracts?view=myDrafts` (and `contracts/export`,
  `contracts/distinct`) = status `Draft` AND (owner, delegate or responsible is the caller OR
  `createdById` is the caller), after the access filter. **The creator of a draft can always see
  and edit their own draft while it is a Draft**, even without another access rule (new access
  rule 6 "creator of a draft"; it ends when the contract leaves Draft).
- `TaskKind` gains **`Draft`**. `GET home` returns one task per contract of `view=myDrafts`
  (scoped by `entityId`), after the other kinds, newest change first:
  `{ kind: 'Draft', title: <contract title or "Untitled draft">, meta: "<counterparty> · started <createdAt date> by <createdByName>", pill: 'Draft', urgency: 'info', contractId, approvalStepId: null, obligationId: null }`.
  `HomeTask` gains optional `canDelete?: boolean` (drafts only) and `createdByName?: string | null`,
  `updatedAt?: string | null`.
- `HomeData` gains `draftsToFinish: number`. Drafts do **not** count in `decisionsThisWeek`.
  `MissingData` tasks are no longer produced for contracts in status `Draft` that are in
  `myDrafts` (one row per draft, not two).
- **`DELETE contracts/{id}`** (new) — deletes a **draft**:
  - allowed for the creator, the owner and Admin (`canDelete`); 403 `not-permitted` otherwise;
  - only status `Draft` **and** never approved/signed (a draft returned from a rejected approval
    may be deleted; its approval history goes with it): otherwise
    **409 `urn:dafa:problem:not-draft`** "Only drafts can be deleted.";
  - removes the contract with its obligations, links, comments, watches, reminders and document
    rows; files are removed from storage best-effort (a storage failure does not fail the
    delete; leftovers show up in reconciliation as orphans);
  - 204; audit `contract.deleted` with `contractId: null`, the number and title in `text`.
  `ContractDetail` gains `canDelete: boolean`.

## 5. Audit log with from/to (owner item 9)

### Types
```ts
type AuditValueType = 'text' | 'date' | 'datetime' | 'number' | 'money' | 'bool' | 'ref' | 'list';
interface AuditChange {
  field: string;            // stable key: 'endDate', 'ownerId', 'cf.costCentre', 'roles', 'smtp.host' …
  label: string;            // 'End date', 'Owner', …
  from: string | null;      // null = was empty / did not exist
  to: string | null;        // null = cleared / removed
  type: AuditValueType;
  currency?: string | null; // for 'money'
}
interface AuditEvent {      // existing + new
  id; at; who; action; contractId; contractTitle; text;
  userId: Id | null;        // null = system/job
  contractNo: string | null;
  actionLabel: string;      // 'Contract updated', 'User changed', …
  area: 'Contract' | 'Approval' | 'Document' | 'Signature' | 'Access' | 'Settings' | 'Users' | 'MasterData' | 'Import' | 'System';
  subject: string | null;   // what was changed when it is not a contract: 'User: Mette Kjær', 'Approval rule: DKK 1–5m'
  changes: AuditChange[];   // [] when the event has no field changes (file opened, sign-in …)
}
```
**Canonical value formats** (the frontend formats per the General settings): `date`
`yyyy-MM-dd`; `datetime` ISO 8601; `number`/`money` invariant decimal (`1250000.5`); `bool`
`true`/`false`; `ref` = **display name, never an id** (person, entity, department, type,
counterparty, tag…; resolved when the event is written; for events stored earlier, resolved on
read, falling back to the stored text); `list` = display names joined with `"; "`; `text` as is.
Secrets are never logged: value `"••••"` on both sides with type `text`.
Existing contract-update events (release 3 `DataJson` with `{field,label,old,new}`) are mapped:
empty string → null, "Yes"/"No" → `true`/`false`, and `type` from the field key
(`startDate|endDate|signedDate|priceAdjustmentDate` date; `annualValue|totalValue` money with the
contract currency of that event when known; `noticePeriodDays|renewalMonths` number;
`autoRenew|changeOfControl` bool; `*Id`/type/entity/department/owner/delegate/responsible/counterparty
ref; else text). Release 2 text-only events keep `changes: []`.

**Every change event carries `changes` (change):** contract create (all filled fields with
`from: null`), update, status changes (`status`), renewal decision, tags, custom fields
(`cf.<key>`), obligations (create/update/complete/delete), links, people roles; approvals
(decision, delegation: `approver` from → to); **all admin/settings changes**: users and access
(roles, departments, managed entities, active, signing right), legal entities, departments,
contract types, currencies, tags, counterparties (+merge), custom fields, field rules, approval
rules, reminder settings, notification settings and templates (subject/body per event,
channels, recipients), retention rules, templates and template categories, e-signature settings,
general settings (date/number format, features, session timeout, counterparty creation,
branding/logo: file name), job schedules, sync sources, holiday cover (§2), saved shared views,
bulk actions (one event per contract). Collections are logged per changed element, e.g.
`field: 'roles', type: 'list', from: 'Reader', to: 'Reader; Approver'`.

### Routes
`GET admin/audit` **(extended)** — Admin. Query `AuditQuery`:
| Parameter | Meaning |
|---|---|
| `contractId` | one contract (exists) |
| `userId` | acting user |
| `action` | repeatable; exact action key (`contract.updated`) |
| `area` | repeatable |
| `field` | events having a change with this `field` key |
| `from`, `to` | `yyyy-MM-dd`, inclusive, on `at` (server local date) |
| `q` | contains in `text`, `subject`, contract no/title, any change label/from/to |
| `changesOnly` | `true` = only events with at least one change |
| `page`, `pageSize` | default 1 / 50, max 200 |
Malformed → 400 on that parameter. Response `Paged<AuditEvent>` newest first.

`GET admin/audit/facets` — Admin → `AuditFacets`
`{ actions: {value,label,area}[], fields: {value,label}[], users: {id,name}[] }` — the distinct
actions, change fields and acting users present in the log (for the filter lists), sorted by label.

`GET admin/audit/export?<AuditQuery without page>` — Admin → CSV (`text/csv; charset=utf-8`, with
BOM, separator `;`, CRLF, values quoted, formula-injection guard as the contract export:
a leading `= + - @` gets a `'` prefix), file name `audit-log-YYYY-MM-DD.csv`, max 50 000 rows.
**One row per change** (an event without changes gives one row with empty field columns).
Columns: `When;User;Area;Action;Contract no;Contract;Subject;Field;From;To;Text`. `From`/`To` in
canonical format.

`ContractDetail.activity[]` (`ActivityEntry`) gains `id: Id`, `action: string`,
`changes: AuditChange[]` (same data as the audit log, for everyone who can see the contract).

## 6. E-mail as HTML, outbox (owner item 10)

### 6.1 HTML rendering
Every e-mail is stored and sent as multipart: an **HTML** body and a **plain-text** body.
The admin still edits subject and body as **plain text with `{{placeholders}}`** (release 3); the
server wraps the rendered body in the branded layout:
- header band with the logo (`full` variant; text app name when none) and app name; the subject
  as heading; body paragraphs (blank line = new paragraph, single newline = `<br>`, URLs and
  `{{contract.url}}` become links, **all inserted values HTML-encoded**); a primary button
  "Open in DAFA Contracts" when the event has a `contract.url`; a facts table (contract no,
  counterparty, deadline) when the event has them; footer "You receive this because … · Change
  your notification settings" with a link to `/preferences`.
- Self-contained: inline CSS / `<style>` only, table layout, max width 600 px, **no scripts, no
  forms, no external resources** except the logo, which is embedded as a `data:` URI (or `cid:`
  when sent; the stored copy uses `data:`). Light background; `color-scheme: light`.
- The stored HTML is exactly what the recipient received (stored at send time, not re-rendered).

### 6.2 Template preview
`POST admin/notification-settings/preview` body `TemplatePreviewInput` (unchanged) → `TemplatePreview`
gains **`html: string`** (the full document as in 6.1, sample values) and `text: string` (plain-text
version). `subject`, `body`, `unknown` unchanged.

### 6.3 Outbox
```ts
type OutboxStatus = 'Queued' | 'Sent' | 'Failed' | 'Stored';   // Stored = test mode, nothing left the app
interface OutboxItem {
  id: Id; createdAt: string; sentAt: string | null;
  recipientId: Id | null; recipientName: string; recipientEmail: string;
  subject: string;
  event: NotificationEvent | 'Digest' | 'Other'; eventLabel: string;
  status: OutboxStatus; error: string | null;
  channel: 'Email';
  contractId: Id | null; contractNo: string | null;
  resentFromId: Id | null;        // set on a copy made by "Resend"
}
interface OutboxDetail extends OutboxItem {
  html: string;                   // complete HTML document, as sent
  text: string;                   // plain-text version
  headers: { from: string; to: string; replyTo: string | null; messageId: string | null; sentAt: string | null; status: OutboxStatus; error: string | null };
  attempts: number;
}
interface OutboxQuery { q?: string; recipient?: string; event?: string; status?: OutboxStatus; from?: string; to?: string; page?: number; pageSize?: number }
```
| Route | Who | Result |
|---|---|---|
| `GET admin/outbox/messages?<OutboxQuery>` | Admin | `Paged<OutboxItem>` newest first. `q`: contains in subject, recipient name/e-mail; `recipient`: contains in name or e-mail; `event`: exact; `status`: exact; `from`/`to`: inclusive on `createdAt` date; `pageSize` default 25, max 100. |
| `GET admin/outbox/messages/{id}` | Admin | `OutboxDetail`. Rows stored before release 5 have no HTML: the server renders one from the stored plain body in the layout (so `html` is never empty). 404 unknown. |
| `POST admin/outbox/messages/{id}/resend` | Admin | 201 `OutboxItem` — a **new** row (same recipient, subject, html, text; `resentFromId` = original; status `Queued`/`Stored`, or `Sent`/`Failed` when sent synchronously). 409 `invalid-state` when the recipient is inactive or has no e-mail ("{name} is no longer active."). Audit `outbox.resent`. |
| `GET admin/outbox` | Admin | unchanged legacy list (kept; not used by the frontend any more). |

The frontend shows `html` in `<iframe sandbox="" srcdoc=…>` (no `allow-scripts`, no
`allow-same-origin`) and prepends a CSP meta
(`default-src 'none'; img-src data: cid:; style-src 'unsafe-inline'`), so scripts and remote
content never run even if a template value contained markup.

## 7. Template form fields (owner item 11)

`GET template-fields` — **any signed-in user** (shown in Settings > Templates, Admin; harmless
for others) → `TemplateFieldCatalog`:
```ts
type TemplateFieldType = 'Text' | 'LongText' | 'Date' | 'Number' | 'Money' | 'YesNo' | 'Person' | 'Choice' | 'MultiChoice' | 'Signature';
type TemplateFieldGroup = 'Contract' | 'Dates' | 'Values' | 'People' | 'Entity' | 'Counterparty' | 'Custom' | 'Signature' | 'System';
interface TemplateField {
  key: string;              // 'contract.title'
  placeholder: string;      // '{{contract.title}}' — exactly what to type in the Word template
  aliases: string[];        // older names the server still fills, e.g. ['title']
  label: string;
  group: TemplateFieldGroup;
  type: TemplateFieldType;
  example: string;          // formatted as the server will write it into the document
  description: string;
  source: 'Standard' | 'Custom' | 'Signature';
  contractTypeIds: Id[];    // [] = every contract type (custom fields limited to types list them)
  contractTypeNames: string[];
  customFieldId: Id | null;
}
interface TemplateFieldCatalog {
  groups: { key: TemplateFieldGroup; label: string; description: string }[];   // in display order
  fields: TemplateField[];                                                     // by group order, then label
  generatedAt: string;
}
```
The list is generated from the same table the document generator uses (`intake/from-template`),
so it always matches what the server can fill. Minimum content:
- **Contract**: `contract.title`, `contract.no`, `contract.type`, `contract.status`,
  `contract.summary`, `contract.governingLaw`, `contract.paymentTerms`, `contract.priceAdjustment`,
  `contract.liabilityCap`, `contract.exclusivity`, `contract.changeOfControl`,
  `contract.autoRenew`, `contract.renewalMonths`, `contract.noticePeriodDays`, `contract.tags`,
  `contract.url`.
- **Dates**: `contract.startDate`, `contract.endDate`, `contract.noticeDeadline`,
  `contract.signedDate`, `contract.priceAdjustmentDate`, `today`.
- **Values**: `contract.annualValue`, `contract.totalValue`, `contract.currency`,
  `contract.annualValueDkk`, `contract.totalValueDkk`.
- **People**: `owner.name|email|title`, `delegate.name|email`, `responsible.name|email`,
  `department.name`.
- **Entity**: `entity.name`, plus `entity.vatNo|address|country` when the entity master has them.
- **Counterparty**: `counterparty.name|vatNo|country|city|email|phone`.
- **Custom**: one per **active** custom field: `custom.<key>` (`cf.<key>` as alias), type mapped
  from the field type, `contractTypeIds` from the field's type restriction, example from the
  field's options/type.
- **Signature**: `signature.dafa.name|title|date`, `signature.counterparty.name|title|date`,
  `signature.block` (the signature lines; filled/anchored by the e-signature provider).
- **System**: `app.name`, `user.name` (who generates the document).
**(change)** `intake/from-template` and `templates/{id}/preview` fill both the dotted keys and
the existing flat aliases (`{{title}}`, `{{counterparty}}`, …), so current templates keep
working. `TemplatePlaceholder` (release 4) gains optional `key: string` (the dotted key).

Export is done by the frontend from this list (CSV: UTF-8 BOM, `;`, CRLF — opens in Excel; and
a print view), so the export can never differ from the list. No export route.

## 8. Unchanged by the other owner items

Items 3 (headings), 4 (dropdowns in a portal), 5 ("Tasks and obligations" — **API names stay
`obligations`, `Obligation`, `ObligationDue`**; only labels change, incl. the default `label` of
the `ObligationDue` notification event, which the backend should return as
"Task or obligation due"), 6 (alignment) and the compact logo in the phone header need no API.
Server-generated texts that say "Obligation(s)" in CSV export headers, notification templates'
default subject/body and home task pills should say "Task/obligation" — list in STATUS if any
remain.

## 9. Endpoint and role summary (release 5)

| Route | Method | Who |
|---|---|---|
| `cover` | GET | any (`scope=all`: Admin) |
| `cover/team` | GET | department head, entity manager, Admin |
| `cover`, `cover/{id}` | POST, PUT, DELETE | self, department head (members), entity manager (home entity), Admin |
| `views/{id}` | PUT, DELETE | creator; Admin for shared (403 otherwise) |
| `contracts?view=myDrafts` | GET | any |
| `contracts/{id}` | DELETE | creator, owner, Admin; Draft only |
| `home` (+ `Draft` tasks, `draftsToFinish`) | GET | any |
| `admin/audit` (+ filters, `changes`), `admin/audit/facets`, `admin/audit/export` | GET | Admin |
| `admin/notification-settings/preview` (+ `html`, `text`) | POST | Admin |
| `admin/outbox/messages`, `admin/outbox/messages/{id}` | GET | Admin |
| `admin/outbox/messages/{id}/resend` | POST | Admin |
| `template-fields` | GET | any |

## 10. Mock

`src/web/src/api/mock` implements every route above with the same rules (access, validation,
problem types), so the demo behaves like the API.
