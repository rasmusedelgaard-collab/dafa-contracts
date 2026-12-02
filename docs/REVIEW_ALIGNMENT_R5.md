# Integration review: frontend client vs backend API (release 5)

Date: 2026-12-02. Branch `build/v1`, on top of frontend release 5 (`0f6cb79`) and backend
release 5 (`ccb1e1a`, `5583d98`, `490ca81`). Reviewed by reading both sides. The backend was not
compiled here (no .NET SDK); GitHub Actions compiles and tests it. The frontend checks were run
here.

Scope: every method of `src/web/src/api/client.ts` that release 5 added or whose backend
behaviour release 5 changed, traced to its controller action, service and DTO, and to the screens
that call it. Compared: verb, route, query names and encoding, body fields, enum strings,
nullability, response shape, status codes, problem `type`, and who the UI offers the action to
against who the API allows.

## Verdict

**No Blocker.** Every release 5 route, parameter, body and response shape matches. One High
finding (documents from templates were filled with nine fields while the new "Available form
fields" list promises about sixty) and three Medium findings were fixed in this change, with
tests. Five of eight Low findings were fixed; three are left as they are, with the reason.

| Severity | Found | Fixed | Left |
|---|---|---|---|
| Blocker | 0 | 0 | 0 |
| High | 1 | 1 | 0 |
| Medium | 3 | 3 | 0 |
| Low | 8 | 5 | 3 |
| Needs a live check | 6 | | |

Paths are relative to `src/web/src` (frontend) and `src/api` (backend). Line numbers are those
of this commit.

## What was asked to be confirmed

| Question | Answer |
|---|---|
| `POST dev/login` returns the same `Me` as `GET me`, with `canManageTeamCover` and `headOfDepartmentIds` | **Yes.** Both call `ContractQueryService.ToMe` (`Dafa.Contracts.Core/Services/ContractQueryService.cs:1045`) on a profile loaded by `AccessProfileLoader` from the database: `GeneralControllers.cs:30` (`me`) and `GeneralControllers.cs:295` (`dev/login`). New test `DevLogin_AnswersWithTheSameMe_AsGetMe_IncludingTheCoverFields` (`tests/Dafa.Contracts.Tests/Release5ApiTests.cs:123`) compares the two answers property by property for an administrator, a department member and a user without access. |
| Shared view needs ContractOwner or Admin on the backend: the UI must not offer "share" to users who get 403 | **Matches.** The API refuses in `CollaborationServices.cs:531`. The "Everyone" choice is only shown when `permissions(me).canCreate`, which is Admin or ContractOwner (`features/Views.tsx:23`, `:231`). There is no way in the UI to turn an existing personal view into a shared one (rename and "Update view" send the stored scope back). The mock now has the same rule on update (L4). |
| Draft creator can see but only edit with the ContractOwner role | **Matches.** The record page takes every edit affordance from the server's `canEdit` (`pages/record/Record.tsx:599`, `:607`, `:848`) and Delete from `canDelete` (`:843`); `ContractAccessRules.CanEdit` (`Dafa.Contracts.Core/Domain/AccessProfile.cs:71`) requires the role. My work links a draft to the record ("Continue"), which is then read-only with "Delete draft". The mock has the same rule; test "the creator of a draft who is not a contract owner any more…" in `lib/r5align.test.ts`. |
| Audit values are canonical and the frontend formats them | **Matches.** `lib/audit.ts:16` formats by `type`: `date` (`yyyy-MM-dd`), `datetime` (the API writes `yyyy-MM-ddTHH:mm:ssZ`), `number`/`money` (invariant decimal, `currency` when sent), `bool` (`true`/`false`), `list` (`"; "` joined), `ref`/`text` as is; null is "Empty". The API maps release 3 rows to the same form (`AuditFormat.Read`). |
| Outbox detail HTML uses a `data:` logo | **Matches.** `OutboxService.GetAsync` and the preview replace `cid:dafa-logo` by a `data:` address (`Dafa.Contracts.Core/Services/OutboxService.cs:265`); the frame's policy is `default-src 'none'; img-src data: cid:; style-src 'unsafe-inline'` (`lib/emailFrame.ts:4`) in an iframe with an empty `sandbox` (`components/EmailFrame.tsx:8`). The app sends no Content-Security-Policy of its own that the `srcdoc` frame would inherit. Needs a look on the test site (live check 3). |
| Cover 404 instead of 403 | **Copes.** The dialogs show the server's sentence ("Cover not found.") as a toast and reload the list (`features/Cover.tsx:73` and the cancel dialog). Edit and Cancel are only shown where `canEdit` (`features/Cover.tsx:192`), so the 404 only appears on a stale list. The mock now answers the same way (M3). |
| Legacy `PUT admin/holiday-cover` | **Removed** (M1). |
| Audit `field` and `q` filters | `field` matches. `q` had two defects (M2), fixed. |
| `emailAllowed` / `inAppAllowed` | **Matches.** `PersonalService.cs:106` sends both; the grid disables a cell that is not allowed and never switches it on (`lib/notificationGrid.ts:14`); absent fields mean allowed. See L6 for a consequence of the rule itself. |

### The backend's "Contract mismatches (release 5)" (docs/STATUS.md), one by one

| # | Mismatch | Does the frontend cope? |
|---|---|---|
| 1 | Logo as inline part; `data:` in the outbox detail and preview | Yes (above). |
| 2 | Shared view needs ContractOwner or Admin | Yes (above). |
| 3 | `canManageTeamCover` without checking that someone falls under the caller | Yes: the Team cover page shows "Nobody to set cover for". The mock checked for people and so could answer `false` where the API says `true`; fixed (M3). |
| 4 | Cover: cycle rule (400 `deputyId`); 404 for a foreign cover | Yes: a 400 with `deputyId` is shown at the Deputy field (`features/Cover.tsx:75`). Mock aligned (M3). |
| 5 | Audit `changes` coverage (no custom field values at create, imports, jobs) | Yes: an event without changes has no expand button. |
| 6 | Audit field keys | Yes: the UI only uses keys it got from `admin/audit/facets`. |
| 7 | Audit `q` matches JSON keys | Was a defect; fixed in the API (M2). |
| 8 | Outbox: `replyTo` null, `messageId` only after a delivery attempt, `Queued` rare | Yes: the Headers tab leaves out what is null. Empty recipient name: L1. |
| 9 | Template fields: no `entity.vatNo`/`entity.address`; some fields blank before the draft exists; no CSV route | Yes: the list is shown as the API sends it and exported in the browser. The mock listed `entity.currency`, which the API does not have; removed (L5). What the form **sends** was the real gap (H1). |
| 10 | Delete draft: plain 403 without `type` when the caller cannot see the contract | Yes: the toast shows the `detail`; the button is only shown where `canDelete`. |
| 11 | Draft creator: see always, edit with the role | Yes (above). |

## Route by route

"OK" means verb, route, parameters, body, response shape, status codes and roles were compared
and match.

| Client method (`api/client.ts`) | Controller action | Result |
|---|---|---|
| `getMe` `:142` | `GeneralControllers.cs:30` | OK. `MeDto` has every field of `Me` + `MeV5`. |
| `devLogin` `:370` | `GeneralControllers.cs:240` | OK, same shape as `me`. Body `{ userId, accessCode? }`. |
| `getHome` `:145` | `GeneralControllers.cs:55` | OK. `entityId` repeated; `draftsToFinish`, task kind `Draft` with `canDelete`, `createdByName`, `updatedAt` (omitted for other kinds, optional in `HomeTask`). `pill: 'Draft'`, `urgency: 'info'` are in the unions. |
| `getContracts`, `exportContracts`, `getDistinct` `:149`, `:150`, `:217` | `ContractsControllers.cs` | OK. `view=myDrafts` is read case-insensitively (`ContractFilterEngine.cs:468`); `createdById`, `createdByName` on list items. |
| `getContract` `:151` | `ContractsControllers.cs:47` | OK. `canDelete`, `createdById`, `createdByName`; `activity[]` with `id`, `action`, `changes`. |
| `deleteContract` `:237` | `Release5Controllers.cs:63` | OK. 204; 409 `urn:dafa:problem:not-draft`; 403 `not-permitted` (may see, may not delete) or plain 403 (may not see); 404. |
| `getViews`, `createView`, `updateView`, `deleteView` `:207`–`:210` | `Release3Controllers.cs:176`–`:188` | OK. `canEdit` = creator, or Admin for a shared view (`CollaborationServices.cs:484`); 403 `not-permitted` with the creator's name (`:589`); 404 for someone else's personal view; `createdAt` added. |
| `getCover` `:232` | `Release5Controllers.cs:28` | OK. `scope=mine\|team\|all`, `includePast=true\|false`; 400 `scope` for anything else; 403 `not-permitted` for `all` without Admin. |
| `getTeamCover` `:233` | `Release5Controllers.cs:32` | OK. 403 `not-permitted` unless administrator, department head or entity manager; the menu item follows `me.canManageTeamCover` (`shell/AppShell.tsx:211`). |
| `createCover` `:234` | `Release5Controllers.cs:36` | OK. 201. Body `{ userId, deputyId, from, to, note }`; the form only sends valid ids and ISO dates, so the JSON binding cannot fail. 400 keys `userId`, `deputyId`, `from`, `to`, `note`; 409 `urn:dafa:problem:cover-overlap` with `existingId`, shown at the end date (`features/Cover.tsx:73`). |
| `updateCover`, `deleteCover` `:235`, `:236` | `Release5Controllers.cs:43`, `:47` | OK. 404 for a cover the caller neither manages nor is deputy of, 403 `not-permitted` for the deputy (`CoverService.cs:359`). |
| `getPreferences`, `updatePreferences` `:202`, `:203` | `Release3Controllers.cs:50`, `:54` | OK. `teams` always `false`, ignored on input; `emailAllowed`, `inAppAllowed` read-only (sent back by the client, ignored by the API). |
| `admin.getNotificationSettings`, `updateNotificationSettings` `:330`, `:331` | `Release3Controllers.cs:467`, `:471` | OK. Channels `Email`, `InApp`; a `Teams` entry is dropped, never returned. The UI offers two channels. |
| `admin.previewNotificationTemplate` `:332` | `Release3Controllers.cs:475` | OK. `html`, `text` added; `unknown` unchanged; 400 `event` for an unknown event. |
| `admin.getAudit` `:272` | `Release5Controllers.cs:92` | OK. `contractId`, `userId`, `action` (repeated), `area` (repeated), `field`, `from`, `to`, `q`, `changesOnly`, `page`, `pageSize`. Empty values are not sent (`qs`). Areas are the ten of `AuditArea`. |
| `admin.getAuditFacets` `:361` | `Release5Controllers.cs:96` | OK. `{ actions[{value,label,area}], fields[{value,label}], users[{id,name}] }`. |
| `admin.exportAudit` `:362` | `Release5Controllers.cs:100` | OK. Same query without `page`; file name from `Content-Disposition`. |
| `admin.getOutboxMessages` `:363` | `Release5Controllers.cs:109` | OK. `q`, `recipient`, `event`, `status`, `from`, `to`, `page`, `pageSize`; statuses `Queued\|Sent\|Failed\|Stored`. See L1–L3. |
| `admin.getOutboxMessage` `:364` | `Release5Controllers.cs:113` | OK. `html`, `text`, `headers`, `attempts`. |
| `admin.resendOutboxMessage` `:365` | `Release5Controllers.cs:117` | OK. 201 with the new row; 409 `invalid-state` with a sentence. |
| `getTemplateFields` `:238` | `Release5Controllers.cs:56` | OK. Group keys, field types and `source` are the strings of the unions. |
| `getTemplatePreview` `:221` | `Release4Controllers.cs:97` | OK. `placeholders[].key` added. |
| `fromTemplate` `:173` | `ContractsControllers.cs:236` | Shape OK. **What the form sent was not enough: H1.** |
| `admin.getHolidayCover` `:275` | `AdminController.cs:237` | OK, read-only, not used by any screen. The PUT is gone (M1). |
| `admin.getOutbox` `:273` | `AdminController.cs:216` | OK, legacy, not used by any screen (L8). |

## Findings

### High

**H1. A document made from a template got 9 of about 60 fields.**
The form sent `title`, `entity`, `counterparty`, `startDate`, `endDate`, `noticePeriodDays`,
`currency`, `paymentTerms`, `governingLaw` and nothing else (`pages/newcontract/NewContract.tsx`,
before this change). The API fills a template from the placeholder registry: the form's values
by dotted key or older name, completed from the rows behind the ids among the fields
(`Dafa.Contracts.Core/Services/ContractPartsServices.cs:569`,
`Dafa.Contracts.Core/Services/TemplateFields.cs:441`). No id was sent, so `{{owner.name}}`,
`{{owner.email}}`, `{{delegate.name}}`, `{{department.name}}`, `{{contract.type}}`,
`{{counterparty.vatNo}}`, `{{contract.annualValue}}`, `{{contract.summary}}`, every
`{{custom.<key>}}` and more came out blank, although Settings > Templates > "Available form
fields" lists them as fields the server fills. The mock could not show it: it only knew flat
names.
*Fix (frontend):* `lib/templateValues.ts` builds the fields: every form field under its dotted
key, the ids `entityId`, `departmentId`, `typeId`, `supplierId`, `ownerId`, `delegateId`,
`responsibleId` (empty ones left out), active custom fields as `custom.<key>` in readable form,
the notice deadline calculated in the browser (the API only derives it from an ISO end date, and
dates are written as the user reads them), amounts grouped the way the API reads them back for
the DKK fields (`1,250,000.5`), and `title` for the file name
(`pages/newcontract/NewContract.tsx:424`). The mock now fills dotted keys, older names and the
rows behind the ids as the API does (`api/mock/templateFields.ts:180`, `api/mock/mockApi.ts:1573`).
Tests: `lib/r5align.test.ts` "H1" (7 tests). No backend change.

### Medium

**M1. `PUT admin/holiday-cover` replaced every cover without the self-service checks.**
`AdminService.ReplaceHolidayCoverAsync` deleted all rows and inserted the given list: no overlap
check, no cycle check, no "already ended", no 366-day limit, and it dropped `note`, `createdById`
and `createdAt` of every cover people had set for themselves. The audit event had no per-cover
changes. Admin only, and no screen calls it any more.
*Fix (backend, smallest):* the action and the service method are removed
(`Dafa.Contracts.Api/Controllers/AdminController.cs:237` keeps the read-only GET). Client, `Api`
interface and mock lost `updateHolidayCover`. Tests: `TheLegacyHolidayCoverList_CanBeRead_ButNoLongerReplaced`
(`tests/Dafa.Contracts.Tests/Release5ApiTests.cs:145`); `lib/r5align.test.ts` "M1".

**M2. Audit text search: Danish letters never matched a changed value; JSON words matched everything.**
The change data is stored as JSON written by `JsonDefaults`, which escapes every non-ASCII letter
and `&`, `'`, `+`, `<`, `>` ("Indkøb & Logistik" is stored as `Indkøb & Logistik`).
`q` searched the stored text for the term as typed, so a search for "København" or "Kjær" found a
value only when it also happened to be in the event text. And a term that is part of the JSON
itself (`new`, `old`, `label`, `field`, `type`, `date`, `text`, `number`, `list`, …) matched every
event with changes (the backend listed this as mismatch 7).
*Fix (backend):* the term is searched in its stored form (`AuditLogService.StoredForm`), and for
a term that can collide with a key or type name the keys and type names are removed from the
stored text before matching (`Dafa.Contracts.Core/Services/AuditLogService.cs:266`, `:310`).
Text, subject and contract number/title are searched as before. Test:
`TheTextSearch_FindsDanishLettersInChangedValues_AndDoesNotMatchTheJsonAroundThem`
(`tests/Dafa.Contracts.Tests/Release5Tests.cs:461`).
The `field` filter was checked and is right: exact key, same serializer on both sides
(`AuditLogService.cs:234`).

**M3. The mock answered differently from the API for cover, so the demo and the end-to-end run could pass on behaviour the API does not have.**
(a) `canManageTeamCover` was true only when somebody fell under the caller; the API goes by the
function (`CoverService.cs:35`). (b) Changing or cancelling a cover the caller has nothing to do
with was 403; the API says 404, and 403 only to the deputy (`CoverService.cs:359`). (c) The API
refuses a deputy chain that leads back to the person in the same period (400 `deputyId`,
`CoverService.cs:297`); the mock accepted it.
*Fix (mock):* `api/mock/r5.ts:140` (`managesOthers`), `:145` (`editableCover`), `:271` with
`lib/cover.ts:55` (`coverCycle`). Tests: `lib/r5align.test.ts` "M3" (4 tests).

### Low

**L1. Outbox: empty recipient name.** The API sends `recipientName: ""` when the recipient is not
(or no longer) a user (`OutboxService.cs:87`); the list showed an empty first line and the dialog
"To  · …". *Fixed (frontend):* the address is shown instead (`lib/outbox.ts`,
`pages/settings/Logs.tsx:290`, `:300`, `:528`). The mock now sends `""` too.

**L2. Outbox: no way to filter on `Digest` or `Other`.** `OutboxItem.event` can be either and the
API accepts both as `event` (`OutboxService.cs:65`); the filter only listed the notification
events. *Fixed (frontend):* two more options (`pages/settings/Logs.tsx:443`).

**L3. Outbox: "from"/"to" were UTC days; the audit log uses business days.** A message written
at 00:30 Danish time counted as the day before. *Fixed (backend):* both use
`AuditLogService.StartOfDayUtc` (`OutboxService.cs:162`, `:167`).

**L4. Mock: shared views.** The audit action was `view.shared-changed` (API: `view.created`,
`view.updated`, `view.deleted`), update and delete were not audited, and a view that was already
shared could not be changed by a creator who had lost the ContractOwner role (the API only checks
the role when a view **becomes** shared). *Fixed (mock):* `api/mock/r3.ts:298`, `:1076`–`:1098`.

**L5. Mock: `entity.currency` in the form fields.** The API has `entity.name` and
`entity.country` only. *Fixed (mock).*

**L6. Preferences: a channel the administrator switches off is stored as off for everyone who saves.**
`PersonalService.cs:173` stores `email`/`inApp` as false when the event or channel is not
allowed, as CONTRACT_V5 section 1 says. If the administrator later allows it again, people who
saved their settings in between have it off and must switch it on themselves. *Not changed:* it
is the agreed rule; noted so nobody is surprised.

**L7. Audit facets: the "Changed field" list is built from the newest 5 000 events with changes**
(`AuditLogService.cs:409`). A field that was last changed before that is not offered as a filter
(it is still found by text search). *Not changed:* fine for the expected volume.

**L8. Legacy routes that no screen uses stay:** `GET admin/outbox` (still lists Teams rows of
earlier releases) and `GET admin/holiday-cover`. Admin only, read-only. *Not changed.*

## Part 3: dependency advisories and the analyzer warning

CI reported (run 46932517641, job "api"):

| Package | Advisory | What it is | Affected | Fixed in | Is the app affected? | Done |
|---|---|---|---|---|---|---|
| `SQLitePCLRaw.lib.e_sqlite3` 2.1.11 (through `Microsoft.EntityFrameworkCore.Sqlite` 10.0.0) | GHSA-2m69-gcr7-jv3q / CVE-2025-6965, high | The bundled SQLite is older than 3.50.2: memory corruption when the number of aggregate terms in a query exceeds the columns available. Needs the ability to run crafted SQL. | every version up to 2.1.11 | later versions of the 2.1 line (bundle 2.1.13, 2.1.14) | **In practice no.** SQLite is the database of local development and of the tests only (`appsettings.json`: `Database:Provider=Sqlite`; production and the test site use SQL Server), and every query is generated by EF Core with parameters: no user can supply SQL. | Explicit reference `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14 in `Dafa.Contracts.Infrastructure.csproj:32` (same 2.1 line as Microsoft.Data.Sqlite 10.0.0 was built for), which lifts the native library. |
| `System.Security.Cryptography.Pkcs` 9.0.4 (through `Microsoft.Data.SqlClient`) | GHSA-846f-f764-76mx / CVE-2026-84008, high | `SignedCms.CheckSignature` re-parses attacker-supplied X.509 data: quadratic CPU use (denial of service). | 8.0.0–8.0.1, 9.0.0–9.0.20, 10.0.0–10.0.12 | 8.0.2, 9.0.21, 10.0.13 | **No.** The app never calls `SignedCms` or `EnvelopedCms` (searched `src/api` and `tests`); certificates are only loaded with `X509CertificateLoader` and used to sign tokens. | Explicit reference `System.Security.Cryptography.Pkcs` 10.0.13. |
| same | GHSA-2fmv-rv2c-59x7 / CVE-2026-70162, moderate | On Windows, `EnvelopedCms.Decode` does quadratic work on attacker-supplied CMS attributes (denial of service). | as above | as above | **No**, as above. | same reference. |

Also reported, **not changed**: `System.Security.Cryptography.Xml` 9.0.0 in the **test project
only** (seven advisories, among them GHSA-23rf-6693-g89p: denial of service in `EncryptedXml`,
fixed in 9.0.18 / 10.0.10). It comes with the test host packages, is not part of what is
published, and nothing calls `EncryptedXml`. It was not in the request; pinning it is a one-line
change in `tests/Dafa.Contracts.Tests/Dafa.Contracts.Tests.csproj` once the fixed version for all
seven is confirmed.

Sources: the OSV entries of the two Pkcs advisories, the CIRCL and GitLab advisory pages for
CVE-2025-6965 and the NuGet page of `SQLitePCLRaw.bundle_e_sqlite3`. The GitHub advisory pages
themselves and `api.nuget.org` could not be opened from the build environment, so "2.1.14 is
outside the affected range" rests on the advisory's range ("up to 2.1.11") and the package page;
the next CI run shows whether NuGet still reports it.

`xUnit1031` (`tests/Dafa.Contracts.Tests/Release5Tests.cs:299`): the test is now `async Task` and
awaits `AccessProfileLoader.LoadAsync`; its assertions are unchanged.

## Needs a live check on the test site

1. **Schema step 5 on SQL Server** (three `ALTER TABLE … ADD`, two indexes, the two data fixes at
   start): desk-checked and run on SQLite only. After the deployment: the app starts, Settings >
   Audit log and the outbox open, old audit rows show an area.
2. **Audit text search on SQL Server** (M2): search for a Danish word that is only a changed value
   (a department renamed to "Indkøb"), and for "new": the first finds the event, the second does
   not list every event. The search uses `REPLACE` and `LIKE` there, SQLite functions in the tests.
3. **E-mail frame**: open a message in the outbox and the template preview; the logo (PNG or JPEG)
   shows, the layout is styled, nothing is requested from the network. With an SVG logo the header
   shows the app name.
4. **A document from a real Word template** (H1): upload a template that uses `{{owner.name}}`,
   `{{counterparty.vatNo}}`, `{{contract.annualValue}}`, `{{contract.annualValueDkk}}`,
   `{{custom.<key>}}`, make a contract from it and open the file.
5. **`App__BaseUrl`** is set on the site (the deploy workflow writes it from
   `MONSTERASP_SITE_URL`): an e-mail in the outbox has the button and the "notification settings"
   link.
6. **Cover end to end**: a department head sets cover for a member; an approval step that is
   pending for that member moves to the deputy when the hourly job runs ("Run jobs now"); with a
   deputy who cannot approve it stays.

Graph mode (real e-mail as a MIME message) and SharePoint mode have still never run; unchanged by
this review.
