# Tasks Hub: design (Wave TH)

Owner: Task Management (crossbuy-53). AI phrasing and Ask surfaces: the AI tab.
Status: design, 2026-12-09. Stage 1 bug fixes have landed. Nothing in this document is built yet.

## 1. What the owner asked for

1. Every module is linked to tasks and works through them. The Task Management hub receives all of that work already filtered (module, person, team, department, branch, record, period). It can be searched, including in natural language through the AI.
2. Work that has been done becomes a completed task on its own. For example, a doctor examines a patient and a completed task is credited to that doctor.
3. Some work is assigned to another person or doctor, either automatically or by a manager. Every hand-over is kept.
4. Full who-did-what tracking. For example, one person dispensed an item and another processed the return.
5. Completed work counts toward the employee's productivity.
6. Before a task is assigned, the system says how long it usually takes. While the task is open, it flags work that has run far longer than normal.
7. A task can be assigned to a team, not only to a person.

## 2. Principles

- **A task is a pointer to work, not a copy of it.** A projected task carries `EntityType`/`EntityId` back to its source record (encounter, referral, dispense), following the pattern TaskApprovalProjection already uses. The clinical or stock data stays in its own table.
- **One task per unit of work, not per line.** One consultation, one dispense, one return, one goods receipt. Line-level who-did-what stays in BusinessEvents, and the hub reads it from there.
- **Times come from the source record when it has them.** HospitalEncounter has `StartedAt` and `SignedAt`. A consult request has `RequestedAt`, `AcceptedAt` and `AnsweredAt`. A dispense has `PrescribedAt`, `VerifiedAt` and `DispensedAt`. Durations are measured, not typed in.
- **Statistics are deterministic and owned by Tasks.** The AI tab only phrases them (agreed on 2026-12-09). The model never computes a duration.
- **History lives in BusinessEvents.** Assignment, claim, reassignment and completion are events. No parallel history table.

## 3. Data model (one DDL slice: `tasks_hub_slice_001.sql`)

New columns on `TaskItems`. All are nullable and additive, so existing rows are untouched.

| Column | Type | Meaning |
|---|---|---|
| `TaskTypeCode` | nvarchar(80) null | Catalogue key such as `Hospital.Consultation`. Null means a free task with no type, and no duration statistics. |
| `AssigneeTeamId` | int null | The team the task is assigned to. Null means it is assigned to a person only. |
| `StartedAt` | datetime2 null | When the work actually started: the timer, the move to InProgress, or the source's own start time. |
| `Origin` | nvarchar(16) null | `Manual`, `Rule`, `Projection` or `WorkDone`. Null means a legacy row, treated as Manual. |
| `CountsForProductivity` | bit null | Copied from the type when the task is created. Null means legacy, treated as true for Done tasks. |

`TaskTypes` is a per-company catalogue, seeded with system types:

- `ID`, `CompanyId`, `Code` (unique per company), `NameAr`, `NameEn`, `Module`
- `DefaultTeamId` null
- `CountsForProductivity` bit, default 1
- `ManualTargetMinutes` int null. This is a manager's override, used only when there is not yet enough history.
- `IsActive`

`TaskTeams` and `TaskTeamMembers`:

- Team: `ID`, `CompanyId`, `NameAr`, `NameEn`, `LeadEmployeeId` null, `HierarchicalId` null (an optional org unit; a team may span several units), `AutoAssignMode`, `IsActive`.
  - `AutoAssignMode` is `None`, `RoundRobin` or `LeastLoad`. Members who are online are tried first, per house rule.
- Member: `TeamId`, `EmployeeId`, `IsLead`. Unique on (TeamId, EmployeeId).

Both new entities go into the company filter (CompanyQueryFilters, at both declaration sites), the EntityRegistry, and onboarding: the two-step registration.

## 4. Assignment

| Mode | Behaviour | Event |
|---|---|---|
| Person | `AssigneeEmployeeId` is set | `Task.Assigned` (from, to, by, mode=Manual) |
| Team queue | `AssigneeTeamId` set, assignee 0. Every member sees it, and the first one to claim it becomes the assignee. | `Task.AssignedToTeam`, then `Task.Claimed` |
| Team auto | The team's mode picks a member at once | `Task.AssignedToTeam` and `Task.Assigned` (mode=Auto, rule) |
| Manager reassign | Existing Reassign permission. The team lead may reassign within the team. | `Task.Reassigned` (from, to, by, reason) |

Each new event type gets its timeline dispatch arm in the same change. Without one, dispatch stalls.

## 4b. Handover of a long-running task (owner, 2026-12-09)

A person holding a long task (weeks, not hours) can hand it to someone else **at a defined point**. Examples: going on leave, a shift change, a phase finished.

- **Request.** The holder (or the team lead, or the holder's manager) names the receiver. They write a **handover note**, which is required and says what is done, what remains, and where things are. They may also state the **remaining work** in minutes.
- **Capacity first.** Before the request is sent, the screen shows the receiver's capacity (section 5b). The sender sees whether this person can take it.
- **Acceptance.** The receiver accepts or declines with a reason. Until they accept, the task stays with the holder. Nothing is lost, and nobody holds a task they never agreed to.
- **One open handover per task** at a time. A second request is refused until the first is decided or withdrawn.
- **Record.** It is stored in a table `TaskHandovers`: task, from, to, note, remaining minutes, status (Pending / Accepted / Declined / Withdrawn), requested at, decided at, decided by, decline reason. It is also recorded as events with timeline arms: `Task.HandoverRequested`, `Task.HandoverAccepted`, `Task.HandoverDeclined`, `Task.HandoverWithdrawn`.
- **Credit.** Productivity credits each holder for the span they held the task. The spans come from the events, so «who did what» stays exact.
- **Schema.** This is DDL slice `tasks_hub_slice_002.sql`, which goes live through the TARGET tab after the owner approves.

## 5. Duration statistics (`ITaskDurationStats`)

The input is (companyId, taskTypeCode, assigneeEmployeeId?, teamId?).

The sample is Done tasks of that type, completed in the last 180 days. The start of a task is `StartedAt` (stamped the first time it moves to InProgress) or, when it never passed through InProgress, its `CreatedAt`. The SAME start is used for open tasks, so the two sides stay comparable.

**ONE measurement basis on both sides.** The baseline and the elapsed time of an open task are measured the same way. Today the basis is **wall clock**:

- A finished task in the sample counts `CompletedAt - (StartedAt ?? CreatedAt)`.
- An open task counts `now - (StartedAt ?? CreatedAt)`.
- A task that was HANDED OVER (section 4b) is left out of the per-ASSIGNEE sample, because no one person did all of it. It stays in the Team and Company samples, because the work as a whole did take that long.

Hold time is INCLUDED on both sides. When hold time can be excluded, both sides switch together and `DurationBasis` changes. One side is never switched alone: a baseline that counts holds compared against an elapsed time that skips them makes IsOverrun under-fire precisely on the types where holding is normal.

| Field | Type | Meaning |
|---|---|---|
| `DurationBasis` | string | `WallClock` today; `ExcludingHold` later. Phrase only comparisons that this basis supports. |

| Field | Type | Null means |
|---|---|---|
| `MedianMinutes` | int? | No usable sample (see `Reason`) |
| `P75Minutes` | int? | Same as above |
| `P90Minutes` | int? | Same as above |
| `SampleSize` | int | Never null; see below |
| `Baseline` | string | `Assignee` (that person has 10 or more), `Team` (10 or more), `Company` (10 or more), `ManualTarget`, or `None` |
| `Reason` | string? | Null unless `Baseline` is `None` |

What `SampleSize` holds for each `Reason`:

| Reason | SampleSize | Meaning |
|---|---|---|
| `NoTaskType` | always 0 | The task has no type, so there is nothing to compare it with |
| `TypeNeverCompleted` | always 0 | The type exists, but no task of it has been finished in the window |
| `TooFewSamples` | 1 to 9 | There is some history, but too little to quote |
| null | 10 or more | `Baseline` is Assignee, Team or Company |
| null | 0 | `Baseline` is ManualTarget: the manager's target is used and there are no samples |

Overrun for an open task. Every field here uses the same basis as above.

- `ElapsedMinutes`: int.
- `IsOverrun`: bool. This is the **TRIGGER**, based on P90. It is true only when `P90Minutes` is not null and `ElapsedMinutes > P90Minutes`.
- `OverrunRatio`: decimal?. This is the **DESCRIPTION**, based on the median: the elapsed time divided by the median. It does not decide anything. A task can be overrun at a ratio of 1.4, so «ضعف المعتاد» may only be said when the ratio itself is 2 or more.
- `IsOverdue` and `IsOverrun` are permanently **two separate facts**. Overdue means the due DATE has passed (a planning fact). Overrun means the task is slower than USUAL (a performance fact). Never merge them.

Only raw numbers are passed to the AI tab. Arabic wording goes through PageSay on their side.

**Origin values:**

| Origin | Meaning |
|---|---|
| `Manual` | A person created the task |
| `Rule` | An auto-rule created it (low stock, overdue invoice and so on) |
| `Projection` | It mirrors a request in another module that someone still has to ACT on: an approval, a consult request, a referral. It starts open, and its life follows the source: the source is accepted, so the task starts; the source is answered or closed, so the task is done. |
| `WorkDone` | It records work that ALREADY HAPPENED, so the worker is credited: a signed consultation, a completed dispense, a return. It is created Done, with the source's own start and end times. Nobody acts on it. |

## 5b. Capacity of a person (owner, 2026-12-09)

This answers "can this person take more work?". It is shown before a manager assigns, before a handover is sent, and it feeds the LeastLoad mode. It is a deterministic computation with no model. Raw numbers go to the AI tab.

| Field | Type | Meaning |
|---|---|---|
| `OpenTasks` | int | Open tasks the person holds |
| `OverdueTasks` | int | Of those, how many are past their due date |
| `EstimatedTasks` | int | Open tasks that have a baseline (section 5) |
| `UnestimatedTasks` | int | Open tasks without one. They are counted, never guessed |
| `RemainingMinutes` | int | Sum, over the estimated tasks, of `max(0, Median - Elapsed)`. A task already past its median counts 0 remaining here and is reported by `OverrunTasks` |
| `OverrunTasks` | int | Open tasks with `IsOverrun` |
| `DailyCapacityMinutes` | int | 480 by default (a company setting later) |
| `LoadDays` | decimal | `RemainingMinutes / DailyCapacityMinutes` |
| `Online` | bool | Connected now |

Reading it: when `UnestimatedTasks > 0`, `LoadDays` is a FLOOR, not the full load. The AI tab must say so and never present it as the whole picture.

## 6. Read rows for the Ask surfaces (the AI tab writes the surfaces)

Every row is company-scoped and filtered through `ITaskReadAuthorizer` before it is returned. The rows are flat, primitive-only, and bounded.

**Bilingual pairs are never collapsed.** Every display name comes in two fields, `…Ar` and `…En`. The service does not resolve the language:

- The search key needs both halves to match a question asked in either language.
- The reply language follows the MESSAGE, not the screen.

Employee names come from `EmployeeNames`, never from a hand-rolled ternary.

**The window is a parameter, and the service says what it actually served.** The signature is `RowsAsync(AskScope scope, DateTime? from, DateTime? to, CancellationToken ct)`. A request with no window defaults to the last 30 days. The longest window served is 366 days. Every call returns an envelope:

| Field | Type | Meaning |
|---|---|---|
| `Rows` | list | The rows |
| `ServedFrom`, `ServedTo` | DateTime | The window actually served. It may be narrower than requested. |
| `WindowClamped` | bool | True when the requested window was cut down to the maximum |
| `Truncated` | bool | True when the row cap of 500 was hit, so the rows are NOT the whole truth |
| `DurationBasis` | string | As in §5 |

Clamping and truncation are always reported. Saying "nobody" from a clipped window is the failure this envelope exists to prevent.

`tasks.work` → `TaskWorkRow`:

- `TaskId`, `TitleAr`, `TitleEn`, `TaskTypeCode`, `TaskTypeNameAr`, `TaskTypeNameEn`, `Module`
- `Status` (New, InProgress, Done), `IsOverdue`, `IsOverrun`, `OverrunRatio`
- `AssigneeNameAr`, `AssigneeNameEn`, `TeamNameAr`, `TeamNameEn`, `Origin`
- `CreatedAt`, `StartedAt`, `CompletedAt`, `DueDate`
- `ElapsedMinutes`, `MedianMinutes`, `P90Minutes`, `SampleSize`, `Baseline`
- `SourceType`, `SourceLabelAr`, `SourceLabelEn`

Status values go on the row's search key, never on a column's synonyms.

`tasks.activity` → `TaskActivityRow`. This is aggregated server-side by (day, actor, event type, subject), not one row per line:

- `Day`, `ActorNameAr`, `ActorNameEn`, `EventType`, `EventLabelAr`, `EventLabelEn`, `Module`
- `SubjectLabelAr`, `SubjectLabelEn` (for example the item name)
- `Count`, `Quantity` (decimal?, null when it does not apply)
- `SourceType`

## 7. Pilot: the hospital, pharmacy and stock

| Source | Task | Who | Time |
|---|---|---|---|
| HospitalEncounter signed | `Hospital.Consultation`, WorkDone | PractitionerId's employee | StartedAt to SignedAt |
| HospitalConsultRequest | `Hospital.ConsultRequest`. Assigned to the department's team, claimed on accept. | Accepted or answered by | AcceptedAt to AnsweredAt; DueAt is the SLA |
| HospitalReferral | `Hospital.Referral`. To a practitioner, or to a team when only the department or specialty is named. | ToPractitioner, or AcceptedBy | AcceptedAt to ClosedAt |
| HospitalDispense dispensed | `Pharmacy.Dispense`, WorkDone | DispensedBy | VerifiedAt (or PrescribedAt) to DispensedAt |
| HospitalDispenseReturn | `Pharmacy.Return`, WorkDone | ByEmployeeId | At |
| StockMovement issue or return | Activity only (events), plus one WorkDone task per document | The posting user | The posting time |

New BusinessEvent producers are written inside the source's ScopedTx, before commit, with no swallowing catch. Each gets its timeline arm.

**Built (2026-12-09), first round:**

- Events: `HospitalEncounter.Signed`, `HospitalConsultRequest.Requested/Accepted/Answered/Cancelled`, `HospitalDispense.Dispensed` (one per fill). Recorded through `HospitalWorkEvents.RecordAsync` inside the source transaction. The services take the event service as an optional constructor argument.
- Entities `HospitalConsultRequest` and `HospitalDispense` are registered (definition plus lookup). They have no timeline, so they need no timeline arm.
- Rules in `BL/Platform/Orchestration/HospitalWorkRules.cs`: consultation (WorkDone, for the practitioner's employee), consult request (team queue via the type's `DefaultTeamId`, or the named doctor; Accept → Start, Answer → Complete, Cancel → Complete with `NotWork`), and dispense (WorkDone, for the pharmacist).
- The engine gained one action, `Start`. `TaskIntent` gained TaskTypeCode, Origin, AssigneeTeamId, StartedAt and CompletedAt. Complete and Start stamp the source's who and when.
- Task types are seeded on first use from `TaskTypeCatalogue`. No DDL.
- Fixed while verifying end to end: `TaskOrchestrationConsumer` now projects each event in its own scope bound to the event's company (`WorkerScope.ForCompany`). Before this, Complete and Start failed in the real dispatcher with "No company could be resolved". Verified on CrossBuyDB2 with consult request CR #4 → task 29004: queued, then claimed by employee 5 at the acceptance time, then closed at the answer time.
- Second round, the same day:
  - **Internal referrals** (`HospitalReferral.Sent/Accepted/Completed/Declined/Cancelled`, rule `HospitalReferralRule`). External ones are ignored. Verified on CrossBuyDB2 with REF-000005 → task 29005.
  - **Pharmacy returns** (`HospitalDispense.Returned`, one WorkDone task per return row).
  - **Stock documents** (`StockTransfer/StockCount/StockWriteOff.Posted`, rule `StockDocumentWorkRule`, one WorkDone task per document for the poster's employee). These entities are timeline-enabled, so they share one arm in `TimelineEventPresenter`. `PostMovementAsync` deliberately produces nothing, because it runs under every sale.
- Step 4 needs no new DDL. The task types are seeded on first use, which requires `tasks_hub_slice_001` (TaskTypes) on the target database.

## 8. The hub screen (`/Tasks/Hub`)

- **Filters:** module, task type, team, person, department, branch, status, overdue or overrun, origin (manual, rule or work done), period, and linked record.
- **Productivity by person:**
  - work done (count), median time against the type median, and overdue rate;
  - computed on demand;
  - managers see their team; the Manage permission sees everyone.
- **Team queues** with Claim, and Reassign for the team lead.
- An Ask entry point, served by the AI tab's `tasks.work` and `tasks.activity` surfaces.

## 9. Order of work

1. DDL slice and model: task types, teams, and the new TaskItems columns. Register the entities and add the company filter.
2. Assignment service: team, queue, claim, auto modes, and events with timeline arms.
3. `ITaskDurationStats`, plus overrun on open tasks.
3b. Capacity of a person (5b).
3c. Handover of long tasks (4b): DDL slice 002, service, screen.
4. Hospital, pharmacy and stock projections and event producers.
5. `TaskWorkRow` and `TaskActivityRow` read services, handed to the AI tab.
6. Hub screen with filters, productivity, and queues. Screenshots go to the owner. **Built 2026-12-09:** `/Tasks/Hub` (TasksController.HubScreen.cs, Views/Tasks/Hub.cshtml). The shaping is pure, in `TaskHubScreen.Build` over `WorkAsync` rows. It covers KPIs, filters (q/module/type/team/person/status/flag/origin/days), 25 per page, productivity (done, median, pace, late rate) and team queues with Claim. The AI tab gets a toolbar spot: `#tasksHubAi`. 7 tests. No DDL.
7. The fact list for the page assistant, handed to the AI tab. **Done 2026-12-09 by the AI tab** (TasksHubPage, "tasks.hub").
8. **Built 2026-12-10:** hub filters by the assignee's **branch** and **department** (TaskWorkRow.BranchId / DepartmentId and their names). The new **«من فعل ماذا / Who did what»** card shows ActivityAsync rows (ActorEmployeeId added) and follows the person and module filters. Every event action now has an Arabic verb (`TaskHubReadService.ActionLabel`). 46/46 TasksHub tests. No DDL.
9. **Built 2026-12-10, every module works through tasks:** `BusinessDocumentWorkRule` (RuleType "DocumentWork", switchable on the auto-rules screen) turns the events the modules ALREADY record into WorkDone tasks for the actor. They are SalesInvoice.Created (back-office only), PurchaseInvoice.Created, GoodsReceipt.Posted, ManufWorkOrder.Completed, Customer/Lead/Opportunity/CrmAccount.Created, Lead.Converted and Opportunity.Won.
   - **Excluded:** cashier sales (`SalesInvoiceEventPayload.Channel = "Pos"`, set by PosOrderService through the new optional `channel` parameter); steps and edits; reversals; approvals (they already have approval tasks); and events with no actor.
   - **Titles:** never a person's name (lead and customer titles use #id).
   - **Proven end to end on DB2:** lead #1033 became task 29006.
   - 57/57 TasksHub tests. No DDL.
10. **Built 2026-12-10, the cashier's unit of work is the shift:**
   - `PosSetupService.CloseShiftAsync` records `PosShift.Closed` inside the close transaction. This covers the restaurant cashier, the hypermarket lane and an offline-synced close. The payload carries the terminal, shift type, opener and closer, the open/close times, the number of paid sales, the sales total and the cash variance.
   - `PosShiftWorkRule` creates one WorkDone task per shift for the cashier who OPENED it, timed from open to close. The title holds the sales count with correct Arabic counted nouns.
   - New registry entity `PosShift`, whose route is the Z report.
   - Proven end to end on DB2: hyper1 opened and closed shift 7147 on ZZ-D38-T, which became task 29007 (67 s).
   - CrmPlatformRegistryTests.R10 now names the 4 entities the Tasks hub added.
11. **Built 2026-12-10, accounting and HR:**
   - **New events.** `JournalEntry.Posted` is recorded in `PostInternalAsync` for a MANUAL entry with no source document; the credit goes to the preparer (CreatedBy), not the approver. `JournalEntry.PayrollPosted` is recorded after `PostPayrollRunAsync` and carries totals only; the credit goes to whoever posted it.
   - **Wiring.** Both events have timeline presentations and are mapped in BusinessDocumentWorkRule via `CreditField`. Task types: Accounting.ManualJournal, Hr.PayrollRun.
   - **Proven end to end on DB2:** JV-2026-004054 became task 29008 for the preparer, and all 4 consumers finished. Its reversal JV-2026-004055 made no task, and the test entry is reversed.
   - **Payroll** is proven by tests only. A real run would rewrite a month's payslips.
   - **Receipts and payments:** first deferred, then built as item 12 (the deferral reasoning was too cautious, see there).

12. **Built 2026-12-10, receipt and payment vouchers:**
   - **Producers.** `Receipt.Created` is recorded in `ReceivableService.CreateReceiptAsync` and `Payment.Created` in `PayableService.CreatePaymentAsync`, inside the transaction before commit. Payload: `MoneyDocEventPayload` (docNo, amount, method, partyName, channel, journalNumber, reason), Internal.
   - **Reversal.** `JournalEntryService.ReverseAsync` also records `Receipt.Reversed` / `Payment.Reversed` on the voucher when the reversed entry's SourceType is Receipt/Payment. This is needed because the timeline cut-over drops legacy items stamped at or after the first real event, and the legacy Reversed row is stamped at the reversal time. Legacy allocation rows are stamped at the voucher's CreatedAt, before the event, so they stay.
   - **Exclusions.** `CreateReceiptAsync` gained an optional `channel`. The till passes "Pos" (the shift is the unit of work), and a progress bill's retention / advance-recovery vouchers pass "ProjectBilling". BusinessDocumentWorkRule skips both channels.
   - **Presentation and tasks.** The timeline shows the number, party, amount, method and entry; a payload without docNo keeps the generic title. Task types: Accounting.Receipt «سند قبض», Accounting.Payment «سند دفع». Reversals make no task.
   - **Proven end to end on DB2:** RC-2026-11553 (1.25, customer 3) became task 29009 for emp 5. Reversing its entry JV-2026-004056 (by JV-2026-004057) recorded Receipt.Reversed, all 4 consumers finished, and no new task was made. Both items show on /Accounting/MovementSummary/11553?kind=Receipt.
   - **Allocations (same day, later):** `Receipt.Allocated` / `Payment.Allocated` are recorded with one event per allocation row (DedupKey = allocation id). The payload adds appliedToId/appliedToNo, and the timeline shows «تخصيص على فاتورة SV-…». They make no task. They are skipped on the till (channel Pos) to keep the checkout light; the read-time history still shows those allocations. Proven: RC-2026-11554 (customer 1, 1.25) was allocated to SV-2026-12580; both events got 4/4 consumers Done and made one task, 29010. The test receipt stays on DB2 as a 1.25 partial payment.

13. **Built 2026-12-10, sales and purchase returns:**
   - **Producers.** `SalesReturn.Created` / `PurchaseReturn.Created` come from CreateSalesReturnAsync / CreatePurchaseReturnAsync. `.Updated` comes from the Edit methods (the re-post). `.Reversed` comes from JournalEntryService.ReverseAsync for every reversed entry whose SourceType is SalesReturn/PurchaseReturn. This mirrors LegacyReturnTimeline item for item, so the cut-over loses nothing.
   - **Payload and transactions.** Payload: `ReturnDocEventPayload`. CreatePurchaseReturnAsync has no transaction of its own, so its event opens one or joins the caller's.
   - **Cashier returns.** CreateSalesReturnAsync gained an optional `channel`. PosOrderService and HyperPosController pass "Pos", and those returns make no task. The hospital's disposal-to-vendor return stays a task, because nothing else counts it.
   - **Tasks.** Task types: Sales.Return «مرتجع مبيعات», Purchasing.Return «مرتجع مشتريات». Edits and reversals make no task.
   - **Proven end to end on DB2** (on the AI tab's .tm73): CN-2026-04060 (customer 3, 1.00, a service line) was edited to 2.00. That produced Created, then Reversed (JV-2026-004059 by JV-2026-004060), then Updated (JV-2026-004061). Every event got 4/4 consumers Done, and there was one task, 29011. The test credit note stays on DB2.
   - **Reversal reasons.** These are stored in English by the reversing service (e.g. "Edit of return …"). `TimelineEventPresenter.ReasonAr` names the known ones in Arabic on the Arabic line.

14. **Built 2026-12-10, internal cash transfers:**
   - **Event.** `BankService.TransferAsync` now runs in one transaction (its own, or the caller's) and records `JournalEntry.CashTransferred` on the transfer's entry. It is Confidential, like the other entry events. The payload is `CashTransferPayload`: entry number, amount, and both accounts as code + name (AR/EN). BankService takes an optional `IBusinessEventService`.
   - **Task and display.** Task type: Accounting.CashTransfer «تحويل نقدي», credited to the actor. The timeline line reads «حُوِّل مبلغ … من … إلى … بالقيد …».
   - **Fixes in passing.** The transfer's line notes now carry both languages; one line used to store "Outgoing transfer" in the Arabic column. The journal-entry screen's «المصدر» badge now names the source type in Arabic instead of the raw code.
   - **Proven end to end:** JV-2026-004062 (1.00 from 110101 to 110102) became task 29012, with 4/4 consumers Done. It was then reversed by JV-2026-004063, making no task, so balances are unchanged.
   - **Not yet:** bank reconciliation. It has no registered entity, so it needs a definition and onboarding first.

15. **Built 2026-12-10, construction daily site report:**
   - **Registration.** New entity `DailySiteReport` (definition + resolve case; Projects scope; no timeline). Its route is `/Tasks/SiteReport/{id}`, which finds the report's project in the caller's company and redirects to `/Project/DailySiteReports?projectId=…`.
   - **Producer.** `ConstructionDailySiteReportService.TransitionAsync` takes an optional `IBusinessEventService`. After the row-version save and before commit, it records `DailySiteReport.Submitted|Reviewed|Approved` with `SiteReportEventPayload` (project code/name, site, date, revision, at).
   - **Rules.** There are three, because the orchestrator applies one decision per rule per event:
     - SiteReportWorkRule: Submitted → WorkDone for the engineer.
     - SiteReportReviewRule: Submitted → a review task in the team queue; Reviewed → that task done, credited to the reviewer.
     - SiteReportApprovalRule: Reviewed → an approval task; Approved → that task done, credited to the approver.
   - **Task types:** Projects.SiteReport / SiteReportReview / SiteReportApproval. No deadlines, because the report carries none.
   - **Status:** built (.tm76) and unit-tested (full flow with three people). The end-to-end check is pending until :7183 runs a build that contains it; DB2 has sites SITE-A/B on project 2021 but no reports yet. The full flow needs three different signed-in people, so only Submit can be proven as Admin.

16. **Built 2026-12-10, fixed assets and maintenance:**
   - **Entity and events.** New entity `FixedAsset` (route /Accounting/FixedAssetDetail/{id}, no timeline). Events: `FixedAsset.Acquired|Disposed|Maintained|MaintenanceScheduled` with `FixedAssetEventPayload`, recorded after each writer succeeds (own-or-joined transaction; these writers have none). Plus `JournalEntry.DepreciationPosted` for the monthly run.
   - **Work done** (AssetWorkRule; BusinessDocumentWorkRule for depreciation):
     - An asset registered by hand. A goods receipt's automatic asset (`FixedAssetInput.Source = "GoodsReceipt"`) and Go-Live opening assets make no task.
     - A disposal.
     - Maintenance logged outside a schedule.
     - The depreciation run.
   - **Maintenance due.** Every active schedule keeps exactly one open «صيانة مستحقة» task, due on its NextDueDate, in the team queue (key = schedule + date):
     - MaintenanceDueCloseRule closes the previous one. Logged maintenance credits whoever logged it; a schedule moved, stopped, deleted or whose asset was disposed closes it as not-work.
     - MaintenanceDueOpenRule opens the next one.
     - Program.cs registers close before open.
   - **Not covered:** existing schedules get their task the first time they are saved or maintained; there is no backfill.
   - **Status:** built and unit-tested (full schedule cycle, double-count guards). End-to-end is pending a :7183 build ≥ .tm76.

17. **Built 2026-12-10, restaurant kitchen exceptions:**
   - **Source.** `PosPreparationService` already records `PosOrder.ShortageRecorded` (per order/line/item, when ShortageAllowed lets service continue) and `PosOrder.WasteRecorded` (a cooked order cancelled, cost moved to waste). Their payloads now also carry item name/code, warehouse name and receipt number (additive). `PosOrder` has no timeline, so no presenter arm.
   - **Kitchen shortage** (KitchenShortageRule, type `Pos.KitchenShortage` «نقص مكوّن في المطبخ»): ONE task per item + warehouse + day in the team queue, due the same day, linked to the Item (opens its edit screen). Many orders hitting the same empty shelf join the one task. Closed by hand when restocked.
   - **Waste review** (KitchenWasteReviewRule, type `Pos.KitchenWaste` «مراجعة هدر المطبخ»): one task per wasted order with value > 0, team queue, due next day, linked to the order (reference only).
   - **Silent:** `ConsumptionRecorded` (normal path, per line) and the kitchen send itself.
   - **Not covered:** KDS bumps, delivery hand-off and replenishment raise no events yet; auto-closing a shortage on restock is not built.
   - **Status:** unit-tested (TasksHubKitchenTests). Not proven live: no branch on DB2 has ShortageAllowed on, and turning it on would change a restaurant branch for every tab.

18. **Built 2026-12-10, HR renewals (closing what HR2 opens):**
   - **Before:** `HrExpiryFollowUp` (TAB-0's HR2 daily scan) opened «تجديد …» and «تقييم فترة التجربة» tasks with no task type (invisible to the hub's type/module filters) and nothing ever closed a renewal task: a passport renewed in time still turned overdue.
   - **Types:** `Hr.DocumentRenewal`, `Hr.ContractRenewal`, `Hr.ProbationReview`. The scan seeds the TaskTypes rows (it writes TaskItems itself, not through orchestration), stamps the type on new tasks, and stamps legacy untyped ones from their ledger key.
   - **Event:** `HrDocumentService` records `Employee.DocumentExpiryChanged` (Confidential) when an existing document/contract's expiry moves or it is deleted, inside a transaction. `HrRenewalCloseRule` closes the task of the OLD date: renewed (later date) = done, credited to the actor; shortened, cleared or deleted = not-work.
   - **Titles:** Arabic and English employee names are now separate (the Arabic title used to carry the English name).
   - **Live proof (.tm77, DB2):** document 8 renewed 2026-09-13 → 2029-09-13; event 40391; task 28958 Done, credited to employee 5.
   - **Also fixed this step:** `AssetWorkRule` off-schedule maintenance key was 82 chars against `TaskAutoLogs.RuleKey nvarchar(80)` and failed live (SQLite in the tests does not enforce lengths). The uid is now cut to 16 chars and `TasksHubRuleKeyLengthTests` drives every new rule with int.MaxValue ids (proven to fail on the old key). Dispatch 41316 was re-queued after .tm78 and became task 29019. Asset task titles now carry the asset's English name.
   - **Not proven live:** site report. Admin is refused the site-report screen (no SiteReportRead grant), and granting a role needs the owner.

19. **Built 2026-12-10, CRM support tickets:**
   - **Events** (entity `CrmTicket`, no timeline): `CrmTicket.Created` (new, DedupKey per ticket) and `CrmTicket.Assigned` (owner changed), both from `CrmService.SaveTicketAsync`. `CrmTicket.Resolved` (to Resolved/Closed from an open state) and `CrmTicket.Reopened`, both from `UpdateTicketStatusAsync`. A plain edit records nothing. The portal's customer-reply reopen now goes through `UpdateTicketStatusAsync` instead of its own copy, so it also restarts the SLA clock.
   - **Type** `Crm.Ticket` «تذكرة دعم». Exactly one open task per ticket, assigned to the owner (0 = team queue), due at `ResolutionDueAt` (the SLA deadline), so an SLA breach becomes an overdue task with no extra rule.
   - **Rules** (close before open in Program.cs): CrmTicketCloseRule handles Resolved (done, credited to the resolver) and Assigned (done as not-work). CrmTicketOpenRule handles Created/Assigned/Reopened, keyed `CrmTicket:<id>:<uid16>`; the closer completes the latest row under the prefix `CrmTicket:<id>:`.
   - **Not covered:** the first-response deadline (FirstResponseDueAt) has no task of its own; a priority change re-stamps the SLA but does not move the open task's due date.
   - **Live (.tm80):** tickets 1018 and 1019 → tasks 29020 and 29021 for their owner, due at the SLA deadline.
20. **Built 2026-12-10, bank reconciliation:**
   - **Entity and event.** New entity `BankReconciliation` (route /Accounting/Reconciliations?id={id}, no timeline). `BankService.ReconcileAsync` now saves the reconciliation, its lines and `BankReconciliation.Completed` (Confidential) in one transaction.
   - **Work done:** «مطابقة حساب بنكي» (`Accounting.BankReconciliation`), credited to whoever saved it.
   - **Difference:** a reconciliation with a difference opens «فرق مطابقة بنكية» (`Accounting.BankReconDifference`), one open task per BANK ACCOUNT, in the team queue, due in three days. The next reconciliation of that account closes it: balanced = settled (credited), still off = superseded (not-work, and a new task opens with the new amount). Rules: work, close, open (in that order in Program.cs).
   - **Live (.tm82):** reconciliation 2 (difference 25) → tasks 29024 + 29025. Reconciliation 3 (balanced) → task 29026, and 29025 closed and credited.
21. **Built 2026-12-10, ticket first reply and SLA changes:**
   - **First reply.** `Crm.TicketFirstReply` «الرد الأول على تذكرة»: the SLA's first clock gets its own task, held by the owner and due at `FirstResponseDueAt`, open only until the customer is answered. `CrmTicket.Responded` closes it, credited, from all three first-reply writers: the service-desk reply, `MarkRespondedAsync` and the first status change. It follows the owner on reassignment while unanswered; an answered ticket never gets one again.
   - **Priority change.** `CrmTicket.Rescheduled`: when a priority change re-stamps the SLA, the open ticket task and the open first-reply task take the new deadlines.
   - **New orchestration decision** `Reschedule(prefix, due)`: it writes DueDate only, on the latest not-Done task under the prefix, with the same narrowness as SyncProgress. The Stage4 engine guard lists it.
   - **Shared helper.** One recorder, `CrmTicketEvents.RecordAsync` (own-or-joined transaction), used by CrmService and CrmServiceDeskService.
22. **Built 2026-12-11, work-order production:**
   - **Open task.** `Manufacturing.WorkOrderProduction` «تنفيذ أمر تشغيل»: `ManufWorkOrder.Released` opens one task, titled with the item and quantity. It always goes to the manufacturing queue, because work-order payloads carry no employee data by contract (Slice2ProducerTests). It is due on `PlannedEnd`. A late order is therefore overdue in the hub.
   - **Progress.** `ManufWorkOrder.Produced` moves the task progress to produced / planned, capped at 99.
   - **Close.** `Completed` closes the task as not-work, because `BusinessDocumentWorkRule` already credits the completer with «إنجاز أمر تشغيل» and the order must count once. `Cancelled` also closes it as not-work.
   - **Payload.** `ManufWorkOrderEventPayload` gained the additive `ItemNameEn` field. Orders released before this build have no task; there is no backfill.
23. **Built 2026-12-11, team productivity «إنتاجية الفرق»:** a new pill on Tasks → Reports (`?r=teams`).
   - **Period.** It defaults to the last 7 days. «Done» is read against the period of the same length just before it, and the change is shown as a badge.
   - **Two groupings.** By work area: the task type's module, from TaskTypes and then the catalogue; untyped tasks are «General». By team: the members' tasks plus the team's unclaimed queue.
   - **Columns.** Done counts only tasks with CountsForProductivity, so a not-work close is excluded. On-time % is computed over done tasks that had a deadline. Average hours run from start, or creation, to completion. Open, overdue and unclaimed are a snapshot of now.
   - **Code.** The calculator is the pure `TeamProductivity` (BL/TasksHub). `TaskReportService.TeamProductivityAsync` feeds it rows that the read authorizer has already narrowed.
   - **Average hours** skip WorkDone tasks: they are recorded already finished, so their zero duration says nothing about speed.
   - **Live on .tm83 (2026-12-11).**
     - WO-04036 → task 29027: queue, due 12/13, closed not-counted; the completer was credited once by 29029.
     - Ticket 1020 Normal → Urgent: tasks 29030 and 29031 moved to the Urgent deadlines; the first status change closed 29031, credited.
     - The team report renders in AR and EN. The average-hours fix comes after .tm83.
   - **Status:** unit-tested. Live pending a build after .tm82.
24. **Built 2026-12-11, queue sweep «توزيع ما لم يُستلَم»:** a task nobody takes does not wait forever.
   - **Adopt.** A typed task with nobody and no team joins the team that now handles its type (`TaskTypes.DefaultTeamId`). The team is told as when a rule queues a task, and its day starts then. This covers tasks created before the type had a team, e.g. the 8 HR tasks (probation reviews, document and contract renewals).
   - **Hand out.** A queue task that waited 24 hours with nobody claiming it goes to a member by turns, online members first, through the team's own picker. A team in claim mode (None) is handed out by turns too: it had its day. A team with no member gives it to its lead; a team with neither is counted and left.
   - **Waiting since** is the later of the task's creation and its last `Task.AssignedToTeam` event, so a task moved to another team gets a full day there. Tasks on an approved hold are skipped.
   - **Safety.** Each change is a guarded UPDATE (still nobody, still that team), so a member who claims it in the same second wins. One task per transaction: the event inside it, the notification after commit. Events: `Task.Assigned` with assignMode `QueueTimeout` or `QueueTimeoutLead`, and `Task.AssignedToTeam` with `TypeDefault`.
   - **Where it runs.** `TaskQueueSweepService` (BL/TasksHub), called each hour by `TaskEscalationHostedService` in its own company scope. No new hosted service, and no DDL.
   - **Screen.** Tasks → Teams has a new field «أنواع المهام التي يتولاها الفريق» and a column. A type held by another team moves, and the save confirmation says how many types move. An unknown type is refused in red under the field.
   - **Live on .tm86 (2026-12-11).** «فريق الموارد البشرية» (HR team, team 3, lead 5, members 17 and 20) took the three HR types on /Tasks/Teams. At 13:47 the hourly sweep adopted the 8 HR tasks: events 40425-40432, and 24 queue notifications (2 members and the lead, per task). Hand-out comes at the first tick after 24 hours (2026-12-12 about 13:47). Screenshots hub-31.
   - **Status:** unit-tested (`TasksHubQueueSweepTests`, 66/66 with the related suites). The confirmation's Arabic counted nouns were fixed after .tm86 and go live with the next restart.
25. **Built 2026-12-11, the legacy auto-task generator gets types «مهام المولّد القديم»:** TM-7's `TaskGeneratorService` made 276 open tasks with no person, no type and no team, so no queue ever showed them.
   - **Types.** Its five rules now type their tasks: `Sales.OverdueCollection` «تحصيل فاتورة متأخرة», `Manufacturing.WorkOrderQc` «مراجعة جودة أمر تشغيل», `Inventory.LowStockReorder`, `Pos.DeliveryReady`, `Hr.NewEmployeeOnboard`. Origin is Rule. A team takes a type over on /Tasks/Teams and the §9.24 sweep moves the tasks into its queue.
   - **Old tasks.** `StampLegacyAsync` types the old ones from their own `TaskAutoLogs` key. It runs at the start of every generator pass, only touches rows that are still untyped, and never touches a task a person made.
   - **Stale collections.** On DB2, 184 of the 217 open collection tasks were for invoices already fully paid, and 17 for reversed invoices. `CloseSettledCollectionsAsync` closes a collection task once its invoice is no longer Posted, or once its receipt allocations cover GrandTotal (within 0.005). It closes them as not-work: the receipt is already credited to whoever recorded it. New collection tasks skip invoices that are already paid.
   - **Live on .tm87 (2026-12-11 14:28).** The first generator pass stamped 275 tasks and closed 187 collection tasks as not-work. The 31 still open are all Posted and unpaid (10,734.59 owed); none was closed wrongly. «General tasks» in the team report fell from 286 open to 11; the work now shows under Sales (31), Manufacturing (49), Inventory (5), POS (1) and HR. Screenshots hub-32.
   - **Status:** unit-tested (`TasksHubLegacyGeneratorTests`, 3 tests) and live.
26. **Built 2026-12-11, «استلمها الأعضاء / وزّعها النظام» in the team report:** two columns in the «حسب الفريق» table of Tasks → Reports → إنتاجية الفرق, counted within the chosen period.
   - **Claimed:** queue tasks a member took from the queue (`Task.Claimed`).
   - **Auto-handed:** tasks the §9.24 sweep handed out after a day with no taker (`Task.Assigned` with assignMode `QueueTimeout` or `QueueTimeoutLead`).
   - A team that takes its own work shows a high Claimed count; one that waits for the system shows a high Auto-handed count.
   - **Source:** both are read from BusinessEvents and never copied onto the task. `TaskReportService` loads the period's events, and `TeamProductivity` counts them per team row.
   - **Live data:** HR task 28964 was claimed through /Tasks/Hub as Admin (event 40433).
   - **Status:** unit-tested (`TasksHubTeamProductivityTests`, 6 tests). Live after the next restart.
27. **Built 2026-12-11, «وزّع الطابور الآن» and a configurable wait (owner: «مش هننتظر»):**
   - **Button.** Each active team with tasks waiting on /Tasks/Teams has a button that hands out the team's whole queue at once. It uses the same picker as the sweep (by turns, online first, or to the lead when the team has no member) and the same guarded UPDATE.
   - **Event.** It records `Task.Assigned` with assignMode `QueueNow` or `QueueNowLead`. The actor is the manager who pressed the button, and each person is told. The save is confirmed first, with the count and the team name.
   - **Endpoint.** `POST /Tasks/DistributeTeamNow/{id}`, behind the Tasks.Manage gate.
   - **Wait.** Config `Tasks:QueueSweep:WaitHours` sets the wait, in whole hours from 1 to 720. The default is 24.
   - **Report.** «وزّعها النظام» counts every assignMode that starts with "Queue".
   - **Code.** The hourly sweep and the button share one `HandOutAsync`.
   - **Live on .tm88 (2026-12-11 14:50).** The HR team's button handed out its 7 waiting tasks, alternating 17 and 20 (events with assignMode QueueNow, actor 5), and sent 7 notifications.
   - **Fix found live.** The team table counted a member's task under EVERY team that member belongs to, so HR hand-outs also showed under Collection. Now a task with a team counts for that team only, and a teamless task counts for the teams of whoever holds it.
   - **Status:** unit-tested and live. The counting fix is live on .tm89: HR shows 1 claimed and 7 auto-handed; Quality 49 and Collection 31 waiting; nothing is double-counted (hub-35). A no-wrap team-name cell and a footnote that mentions the button ride the next restart.
28. **Built 2026-12-11, maintenance-due backfill «صيانة مستحقة لكل جدول»:** DB2 had 5 active schedules, all past due, and no «صيانة مستحقة» task. They predate the rule, and the rule only fires when a schedule is saved or maintained.
   - **Code.** `MaintenanceService.EnsureDueTasksAsync` raises, for every active schedule of an existing asset whose `TaskAutoLogs` key (`MaintenanceDueOpenRule.KeyFor(schedule, nextDue)`) is missing, the same `FixedAsset.MaintenanceScheduled` fact a save raises.
   - **Idempotent.** The dedup is `…:ensure:{nextDue}`, and the event service returns the existing event on a repeat.
   - **Where it runs.** `TaskEscalationHostedService` calls it every hour, 5 minutes after start, before the queue sweep.
   - **Status:** unit-tested (`TasksHubMaintenanceEnsureTests`; 49/49 with the asset, DI and escalation suites).
   - **Live on .tm90 (2026-12-11 15:15).** The first pass raised 5 ensure facts, and the dispatcher made tasks 29034-29038 «صيانة مستحقة: FA-0001…FA-0005», each due on its schedule's NextDueDate, under Accounting (hub-36).

29. **Built 2026-12-11, production task for every open work order «تنفيذ أمر تشغيل لكل أمر مفتوح»:** DB2 had 12 open work orders (4 Released, 8 InProgress) with no production task. 11 had no business event at all (seeded before the event platform), and one (3038) had a Released event from before the rule.
   - **Code.** `WorkOrderProductionEnsure.EnsureAsync` (BL/Platform/Orchestration). For each Released/InProgress order with no `TaskAutoLogs` key under `WorkOrderProduction:{id}:`, it hands `ITaskOrchestrationService.ProjectAsync` an in-memory `ManufWorkOrder.Released` envelope built from the order's current state, then a `Produced` envelope when part of the quantity is produced.
   - **Why no stored event.** The release happened long ago or outside the event platform. Recording one now would put a transition on the order's timeline that did not happen. The envelope is never stored, and only the production rule reacts to Released.
   - **Idempotent.** The envelope uid is an MD5 of (company, order, part), so a repeat projects the same RuleKey and the ledger refuses a second task. An order that has any key under its prefix is skipped.
   - **Where it runs.** In the hourly `TaskEscalationHostedService` pass, after the maintenance ensure and before the queue sweep, so the new tasks join their type's team in the same pass.
   - **Team.** Team 6 «فريق الإنتاج / Production team» was created through Tasks → Teams: lead Khaled Hassan (18), members 18 and 19, type Manufacturing.WorkOrderProduction (hub-37).
   - **Status:** unit-tested (`TasksHubWorkOrderProductionTests.Open_orders_without_their_task_get_it_once_from_their_current_state`; 12/12 with the maintenance and queue suites). Unit-tested.
   - **Live on .tm91 (2026-12-11 15:45).** The first pass opened tasks 29039-29050, one per open order (WO 1, 26-30, 33, 36, 37, 3034, 3035, 3038), all in team 6's queue and due 2026-12-14 (the orders have no PlannedEnd, so the policy's offset applies). No ManufWorkOrder event was recorded.
   - **The team was not told, and that gap is now closed.** A task a rule creates straight into a team queue told nobody until the 24h sweep handed it out. `TaskOrchestrationService` now takes an optional `ITaskNotificationService` and, after the commit, sends `TaskQueuedForTeamAsync` to the members and the lead (best-effort). This applies to every rule, not only work orders. Test `A_task_created_into_a_team_queue_notifies_the_team`; 178/178 with TasksHub, Orchestration and DI. Live on .tm92 once restarted.
   - **Handed out on .tm91.** «وزّع الطابور الآن» on team 6 gave 6 tasks to Khaled Hassan (18) and 6 to Ahmed Mansour (19) in turn. That recorded 12 Task.Assigned events (40537-40548) and sent 12 notifications. The team report shows Production team auto-handed 12 (hub-38).
   - **Design fix.** The «وزّعها النظام» (auto-handed) badge was red (badge-light-danger), which reads as a fault. It is now neutral (badge-light-dark).
30. **Built 2026-12-11, lab and radiology work «من أدخل النتيجة ومن وقّع التقرير»:** an audit of BusinessEvents (58 types) showed no lab or imaging step at all, even though each order passes through several hands (vision items 2 and 4).
   - **Four facts, four work-done tasks**, each credited to the person who did the step and titled by the order's accession number and test, never the patient:

     | Event | Task | Credited to |
     |---|---|---|
     | `HospitalLabOrder.Resulted` | «إدخال نتيجة تحليل» `Lab.Result` | whoever entered the last missing result |
     | `HospitalLabOrder.Verified` | «اعتماد نتيجة تحليل» `Lab.Verify` | whoever verified; autoverification creates no task |
     | `HospitalRadOrder.Scanned` | «إجراء فحص أشعة» `Radiology.Scan` | whoever ended the scan |
     | `HospitalRadOrder.Signed` | «كتابة تقرير أشعة» `Radiology.Report` | whoever signed |
   - **Times.** Each task's times come from the order row: received → resulted, resulted → verified, scan start → scan end, scan end → signed.
   - **Code.** `HospitalOrderWorkRules.cs` (one base rule and four subclasses). `HospitalLabService` and `HospitalRadiologyService` take an optional `IBusinessEventService` and record the event inside a `ScopedTx` with the step.
   - **Idempotent.** The dedup is `…:once`, so a result corrected and re-entered is the same unit of work.
   - **Not covered.** Lab-device imports and microbiology culture finals, because they have no human step to credit.
   - **Status:** tests `TasksHubHospitalOrderWorkTests` and `HospitalLabTests.Entering_every_result_and_verifying_each_record_one_work_fact`, plus the extended rule-key test; 449/449 with the hospital lab, radiology and micro suites, orchestration, DI and timeline.
   - **Live on .tm93 (2026-12-11 18:00).** Admin ended scan RAD-000004 from the order screen; it had been started on 2026-11-02 and never finished. That recorded event 40549 `HospitalRadOrder.Scanned` (actor 5) and finished task 29051 «إجراء فحص أشعة: RAD-000004 — رنين مغناطيسي», credited to employee 5 and linked to «طلب أشعة #4» (hub-39). Its measured duration is 39 days, which is true of that order: the scan was left open.
   - **Not exercised live.** Lab result entry, verification and report signing, which would mean typing clinical values, verifying them (verification texts the patient) or writing a report. They are covered by the tests.
31. **Built 2026-12-11, admission, discharge and insurance pre-authorization «التنويم والخروج وموافقات التأمين»:** the owner's walk-through runs every case through admission and insurance, but neither left a fact.
   - **Two new entities.** `HospitalAdmission` and `HospitalPreauth`: registry definition plus `ResolveAsync`, no timeline. Both are recorded in the CrmPlatformRegistryTests R10 list.
   - **Work done.** `HospitalAdmission.Admitted`, `.Discharged` and `.SummarySigned` each create a finished task: «قبول مريض للتنويم», «إخراج مريض» and «كتابة ملخص الخروج». Each is credited to the person who did the step and titled «تنويم #id», never the patient's name.
   - **Waiting work.** `HospitalPreauth.Requested` opens «متابعة موافقة التأمين المسبقة» in the insurance queue, due the day after the request. `HospitalPreauth.Decided` closes it, credited to whoever recorded the payer's answer. FHIR answers go through the same `DecidePreauthAsync`. The key ends with a colon, so request 5's answer cannot close request 50's task.
   - **Backfill.** `HospitalPreauthEnsure` runs in the hourly pass with the same in-memory, never-stored envelope as §9.29.
   - **Team.** Team 7 «فريق التأمين الطبي / Medical insurance team» was created through Tasks → Teams: lead Sara Ali (17), members 17 and 20, type Insurance.Preauth.
   - **Live on .tm94 (2026-12-11 18:28).** The first pass gave the 4 requests waiting since 2026-11-03 (PA-000003…006) tasks 29052-29055. They are in team 7's queue and overdue since 2026-11-04, and no HospitalPreauth event was recorded. Employees 17 and 20 got 4 notices each at creation, which is also the live proof of the §9.29 team-queue notice (hub-40).
   - **Design fix in the same turn.** The «من فعل ماذا» card showed «Responded» and «Rescheduled» in English on the Arabic screen. `ActionLabel` now carries Arabic for every action recorded so far (16 added). `TasksHubActionLabelArabicTests` lists every recorded event type and fails on any without Arabic. Live on .tm95.
   - **Status:** `TasksHubHospitalStayWorkTests` (3), `HospitalAdmissionTests.Admitting_and_discharging_each_record_one_work_fact…`, and the extended rule-key test; 427 with hospital, DI, registry and orchestration, and 160/160 TasksHub after the label sweep.
32. **Built 2026-12-11, order follow-ups «متابعة أوامر البيع والشراء»:** an approved sales order waiting for delivery, or a purchase order waiting for receipt, was nobody's task.
   - **No new event.** An order's progress is a quantity, not a transition, so `OrderFollowUpReconcile` reads the truth every 15 minutes in `TaskGeneratorHostedService`, after the generator. It hands `OrderFollowUpRule` in-memory facts (`SalesOrder.AwaitingDelivery/DeliveryProgress/Fulfilled`, `PurchaseOrder.AwaitingReceipt/ReceiptProgress/Fulfilled`) that are never stored, the same pattern as §9.29.
   - **Open.** For each Approved order with no ledger key `OrderFollowUp:{SO|PO}:{id}:`, it opens a queue task: «تسليم أمر بيع» (Sales.OrderDelivery) or «استلام أمر شراء» (Purchasing.OrderReceipt). The task is due on ExpectedDate, or OrderDate + 3 days when there is none, and does not count in productivity. The key ends with ":" so order 5 never matches 50.
   - **Progress.** Delivered or received quantity over ordered quantity, summed over the lines, is synced to the task's percent. It is capped at 99, so only closing the order finishes the task.
   - **Close.** When the order is no longer Approved (fulfilled, closed or cancelled), the task is completed, with no work credit, because the delivery or receipt itself is the work.
   - **Team.** Team 8 «فريق المخازن والمشتريات / Stores & purchasing team» was created through Tasks → Teams: lead 19, members 19 and 21, types Sales.OrderDelivery and Purchasing.OrderReceipt.
   - **Live on .tm96 (2026-12-11 20:08:52).** The first pass opened 6 tasks in team 8's queue: 29056 SO-2026-01009 (due 2026-11-28), and 29057-29061 for PO-2026-02022/02030/02031/02032/02033 (due 2026-11-08 … 2026-12-12, from OrderDate + 3). All are at 0%, because nothing has been received, and 5 are already overdue. Employees 19 and 21 got 6 notices each. Screenshots hub42-order-follow-ups-ar/en.
   - **Status:** `TasksHubOrderFollowUpTests` plus the extended rule-key test (17 keys).
33. **Built 2026-12-11, discount approvals «اعتماد الخصم»:** a salesperson above their own limit asks for a discount approval, and until somebody decides, the deal cannot become a quotation. Before this, the approvers got a notice and nothing more: no list showed who owed the decision or how long it had waited.
   - **One approver set.** `CrmDiscountApprovers.ForAsync` holds the approver set: anyone whose own CRM limit covers the percent, plus the sales managers, never the requester. `RequestDiscountAsync`'s notice now reads it from there, and so does the task (no second copy).
   - **Open.** `CrmDiscountApprovalReconcile` runs every 15 minutes after the order follow-ups. A Pending request without a ledger key `CrmDiscountApproval:{id}:` gets «اعتماد خصم N%: <deal>» (Crm.DiscountApproval, linked to the Opportunity), due the day after the request. If exactly one person may decide, it goes straight to them; otherwise it goes to the queue: the type's team, or the managers' routing.
   - **Close.** Approved or Rejected closes the task at DecidedAt, credited to DecidedBy when the task was still in the queue; an assigned task keeps its holder, like every other fact. Withdrawn, or a request that no longer exists, closes it as not-work.
   - **In-memory facts** (`Opportunity.DiscountAwaitingDecision/Decided/Withdrawn`), never stored, the same pattern as §9.29/§9.32.
   - **English title.** The English title reads the deal's `TitleEn` through `DisplayName.Or`. Live proof showed an English title carrying the Arabic deal name; the code was fixed and the one live row corrected (this fix is in the build after .tm97).
   - **Live on .tm97 (2026-12-11 17:42:51).** The single Pending request (id 1, deal 2024, 18%, asked 2026-11-10 by employee 5) became task 29062 «اعتماد خصم 18%: توريد معدات مطابخ لثلاثة فروع جديدة», due 2026-11-11, so it is a month overdue. It went to the queue because the requester is the company's only sales manager and nobody else's limit covers 18%. The request had been undecidable and invisible. Screenshots hub43-discount-approval-ar/en.
   - **Status:** `TasksHubCrmDiscountApprovalTests` (2), plus the rule-key test (18 keys); 58/58 with order follow-ups, CrmDeal, DI wiring and labels.
34. **Built 2026-12-11, insurance claim batches «دفعات مطالبات التأمين»:** money owed by insurers sat in two states with nobody's name on it: a draft batch not yet sent, and a sent batch nobody chased.
   - **New entity.** `HospitalClaimBatch` (route `/Hospital/Insurance/Batch/{id}`, label BatchNo), added to the R10 list.
   - **Send.** Draft → «إرسال دفعة مطالبات للتأمين» (Insurance.ClaimSubmit), due the 5th of the month after the batch's period. On submission it closes credited to `SubmittedByEmployeeId` at `SubmittedAt`, both real columns.
   - **Chase.** Submitted → «متابعة رد التأمين على دفعة مطالبات» (Insurance.ClaimAnswer), due 30 days after submission. It closes at `SettledAt` once the payer answers (Paid/Partial/Rejected). Rejected lines are not reopened here: the denials worklist owns them.
   - **No invented history.** A batch submitted before the rule existed gets only the follow-up, never a send task created and closed after the fact.
35. **Built 2026-12-11, uninvoiced deliveries «فوترة أذونات التسليم»:** a Posted delivery note with no InvoiceId (the Selling board's own definition) → «فوترة إذن تسليم» (Sales.DeliveryInvoicing), due the day after delivery. Billing (or the note leaving Posted) closes it as not-work, because the invoice already makes its own work-done task.
   - **Shared kit.** §9.34/§9.35 share `StateReconcileKit` (ledger read + in-memory envelope). `TaskGeneratorHostedService` runs every state reconcile from one list, each in its own try/catch, and clears the tracker after a failure.
   - **Status:** `TasksHubClaimBatchAndDeliveryTests` (2), plus the rule-key test (21 keys); 267/267 across TasksHub, registry, DI, CrmDeal and HospitalInsurance.
   - **Live on .tm98 (2026-12-11 18:04:14).** The first pass opened 6 tasks:
     - send: 29063 CLB-202611-KOC-01 and 29065 CLB-202611-GIG-03, due 2026-12-05;
     - chase: 29064 CLB-202611-GIG-02 (sent 11-05, due 12-05) and 29066 CLB-202611-TSTEC-01 (sent 11-18, due 12-18);
     - invoice: 29067/29068 DN-2026-01007/01008, delivered 11-25, due 11-26.
     The Partial batch CLB-202611-GIG-01 got nothing, because the denials worklist owns its rejected lines.
   - **Routing through Tasks → Teams.** Insurance.ClaimSubmit/ClaimAnswer went to team 7 and Sales.DeliveryInvoicing to team 4 (Collection). The 18:07 sweep adopted 29063-29066 into team 7 (events 40550-40553). Screenshots hub44-claim-batches-ar/en, hub44-delivery-invoicing-ar/en and hub44-*-team-types-ar.
36. **Built 2026-12-11, deals past their close date «صفقات تجاوزت موعد إغلاقها»:** 12 of 13 open deals were past ExpectedCloseDate, so the pipeline forecast was stale and nobody was asked to review it.
   - **Open.** An open deal (neither the Stage text nor its pipeline stage says won/lost) with ExpectedCloseDate before today → «مراجعة صفقة تجاوزت موعد إغلاقها: <deal>» (Crm.DealPastClose) for the OWNER, due in 2 days. The English title reads TitleEn.
   - **Close.** The owner moving the date closes it credited to the owner, since revising the forecast is the work. Won, lost or gone closes it as not-work, because the won deal already has its own credited task.
   - **Key.** `CrmDealPastClose:{deal}:{yyyyMMdd}:` carries the close date, so a deal re-forecast and late again gets a NEW task.
   - **«وزّع الطابور الآن» now adopts first.** Proving §9.35 showed a gap: routing a type to a team and pressing the button left the type's existing tasks outside the queue until the hourly sweep. `TaskQueueSweepService.AdoptAsync` (extracted from the sweep's step 1, shared by both paths) now runs first, scoped to that team. On the button path there is no queue notice, because the hand-out notifies a moment later. Test: `TasksHubQueueSweepTests.Hand_out_now_first_takes_in_the_teams_own_types_still_outside_any_queue`.
   - **Live on .tm99 (2026-12-11).** The first pass opened 12 tasks, 29069-29080, one per late deal: 7 for owner 5, 3 for Sara Ali (17) and 2 for Khaled Hassan (18), all due 2026-12-13, with English titles from TitleEn. The 5-minute sweep adopted the delivery tasks 29067/29068 into team 4. Screenshots hub45-deals-past-close-ar/en.
   - **The owner is told (.tm100).** The live proof showed that a task a rule assigns DIRECTLY told nobody. `TaskIntent.NotifyAssignee` (opt-in) now sends the hub's «مهمة جديدة مُسندة إليك» after the commit. It is opt-in because leave and discount requests already notify their approvers. Only §9.36 sets it. The 12 tasks above were created before it and were not re-notified.
   - **The «وزّع الآن» button shows when there is work (.tm100).** A team's "Waiting" now also counts its types' tasks still outside any queue, which is exactly what the button hands out. Verified live on .tm100: the teams page loads with no console errors and the collection team shows 33 waiting.
   - **Status:** `TasksHubCrmDealPastCloseTests` (2), `TasksHubQueueSweepTests` (+2), plus the rule-key test (22 keys); 234/234 TasksHub, orchestration, DI and CrmDeal.
37. **Built 2026-12-12, VAT deadlines «إقرارات ضريبة القيمة المضافة»:** the live data had the Q2 2026 return filed (net 19,150) but never settled, and no return at all for Q3 (July–September), which ended in September. Nobody owned either deadline.
   - **Two steps, one rule (`VatReturnRules.cs`).** This is a reconcile pass like §9.32; TaxService is not touched.
     - **F (file).** The filing cycle is the company's own: the length of its latest return, which must be a whole-month period of 1, 2, 3, 6 or 12 months. Each period of that length that has ENDED since the latest return with no return → queue task «تقديم إقرار ضريبة القيمة المضافة من … إلى …», due the last day of the month after the period. A period still running is not due yet. Filing a covering return completes it as work. A period the cycle moved past without a return closes as not-work.
     - **S (settle).** A return still "Filed" → queue task «تسوية إقرار ضريبة القيمة المضافة», due the same deadline, with the net VAT in the description. "Settled" completes it as work.
   - **Nothing is guessed.** No return at all, or an irregular latest period, means no known cycle, so no task. The settle screen records no user, so neither step names a doer the source does not know; the task's own assignee keeps the credit.
   - **Entities.** `VatReturn` links to /Accounting/VatReturnDetail/{id}. `VatPeriod` is a period with no row yet: its id is its first day as yyyyMMdd and it links to the returns list.
   - **Keys.** `TaskProjection:VatReturn:F:{yyyyMMdd}:` and `TaskProjection:VatReturn:S:{id}:`.
   - **Status:** `TasksHubVatReturnTests` (2), plus the rule-key test (24 keys); 149/149 with the registry, route and link-policy suites.
   - **Live on .tm101 (2026-12-12).** The first pass opened 29081 (file Q3, due 2026-10-31) and 29082 (settle return #4, due 2026-07-31, net 19,150). Team 9 «فريق الحسابات» was created through Tasks → Teams (lead Sara Ali, members Sara and Laila Kamal, both VAT types). «وزّع الطابور الآن» gave 29081 to Laila and 29082 to Sara. Both were already overdue, so escalation flagged their managers at once, which is correct. Both task links open their screens (200, 0 console errors).
   - **The live page showed the dates reversed.** «30-06-2026 إلى 01-04-2026»: ISO dates inside Arabic text flip. Titles now name the months («من 1 أبريل 2026 إلى 30 يونيو 2026» / "1 Apr 2026 to 30 Jun 2026"), and the two live titles were rewritten.
   - **Amber swept from the task screens on the same look.** The «على وشك التصعيد» notice, the «في انتظار التصعيد» badge, High priority, the refusal tone, the board's cap notice and the activity "degraded" line were all amber. They are now primary/info, under the owner's standing ban. The board's cap notice also had English in its Arabic half.
38. **Built 2026-12-12, POS sync conflicts «تعارضات مزامنة نقطة البيع»:** two offline orders replayed in July with a receipt-number mismatch, and the conflicts were still open in December. POS-9e records them for a manager to acknowledge on /Pos/SyncConflicts, but nothing told anyone.
   - **Rule (`PosSyncConflictRules.cs`).** An open conflict → queue task «مراجعة تعارض مزامنة نقطة البيع: <kind> — <receipt>», due the day after it was recorded, with the conflict's detail as the description. "Acknowledged" completes it as work, credited to AckedByEmployeeId when the screen recorded one. A vanished conflict closes as not-work.
   - **Key.** `TaskProjection:PosSyncConflict:{id}:`. Entity `PosSyncConflict` links to the review list.
   - **Note.** PosController.AckSyncConflict passes no employee, so today the acknowledger is not recorded and the task's own assignee keeps the credit. The POS writer was not changed.
39. **Built 2026-12-12, accounting period close «إقفال الفترات المحاسبية»:** every 2026 month that had ended (January–November) was still Open, so back-dated posting into any of them was still possible. Nothing asked anyone to close.
   - **Rule (`PeriodCloseRules.cs`).** A period whose EndDate is before today and is not Closed → queue task «إقفال الفترة المحاسبية: نوفمبر 2026», due 10 days after it ends. The adjustment period is named by number. SoftClosed keeps the task open, because closing is under way, not done. Closed completes it credited to ClosedBy at ClosedAt. A vanished period closes as not-work.
   - **A reopen starts a new close.** The key `TaskProjection:PeriodClose:{id}:{ReopenedAt|0}:` carries the reopen stamp, so a reopened month gets a fresh task instead of hiding behind the done one. The company comes from the fiscal year, because FiscalPeriods has no CompanyID.
   - **Status:** `TasksHubPosConflictAndPeriodCloseTests` (2), plus the rule-key test (26 keys); 160 with registry, route, link and DI; 228/228 TasksHub and orchestration.
   - **Live on .tm102 (2026-12-12).** The first pass opened 29083/29084 (conflicts #8 and #9, receipts T1-OFF001/T1-OFF002, due 2026-07-31) and 29085-29095 (January–November 2026, each due on the 10th of the next month). Accounting.PeriodClose was added to team 9 through Tasks → Teams, which now shows 11 waiting. POS conflicts stay in the general queue: the company has no POS supervisor, only two test cashiers. Task pages, links and /Pos/SyncConflicts and /Accounting/Periods all load with 0 console errors; the escalation notice now renders primary.
   - **Shell amber.** The notification bell's "High" badge (`_NotificationBell.cshtml`) was the last amber on the task pages; it is now primary. The sidebar's per-system coloured dots (yellow/orange among them) were flagged to the owner, and on 2026-12-12 he approved fixing them: every dot is now brand primary (`_MainMenu.cshtml`). POS conflict review was routed to team 9 on the same approval, because a receipt-number mismatch is a financial control.
   - **Drafts surveyed, no rule built.** The live drafts are test debris: the "مشروع اختبار" projects, work orders created by "test", and six numberless sales-invoice drafts from one seeding second that no screen can finish. A task for them would be noise.
40. **Built 2026-12-12, first contact with a new lead «أول تواصل مع عميل محتمل»:** CrmFollowUpRule opens work only when someone SCHEDULES a follow-up. A lead that arrives and is never touched schedules nothing: 13 leads sat at "New" since June and November with no task.
   - **Rule (`CrmLeadFirstContactRules.cs`).** A lead still "New" with no OPEN follow-up task becomes its owner's task, told once (NotifyAssignee); with no owner it goes to the type's queue. Due the day after it arrived, or 2 days from now for a lead already late, so a backlog is not escalated the moment it is first seen.
   - **Close.** Leaving "New" completes it credited to the owner, since moving the lead on is the work. The completion time is when the pass saw the change, because the lead keeps no status history. A vanished lead closes as not-work. A follow-up scheduled later does NOT close it.
   - **Key.** `TaskProjection:CrmLeadFirstContact:{id}:`.
   - **Status:** `TasksHubCrmLeadFirstContactTests` (1), plus the rule-key test (27 keys); 351/351 with TasksHub, orchestration, registry, routes, link policy, DI and CrmFollowUp.
   - **Live on .tm104 (2026-12-12).** The first pass opened 13 tasks, 29096-29108: 9 for employee 5 and one each for 17, 18 and 19. Lead 1028 has no owner and went to the queue. Lead 1032 was skipped because its follow-up is open. The 12 owners got one notice each. All are due 2026-12-13, the backfill grace. The task page and /Crm/Leads load with 0 console errors.
   - **The last yellow on the sidebar.** The active item's bullet was gold #FBBF24 (`crossbuy-brand.css`); it is now white on the navy pill, measured live as rgb(255,255,255).
41. **Built 2026-12-12, reply to a customer conversation «الرد على محادثة عميل»:** the unified inbox stores web-chat and WhatsApp messages, but an unanswered message became nobody's work. Three open conversations had ended with the customer's message since November.
   - **Rule (`CrmConversationReplyRules.cs`).** An OPEN conversation whose customer wrote after our last "Out" message becomes the owner's task, told once (NotifyAssignee), or the queue's. Due a day after the customer wrote, or a day from now when that is already past.
   - **One task per round.** The key `TaskProjection:CrmConvReply:{conversation}:{first unanswered In id}:` makes three messages in a row one task, and a message after our reply a new one. "System" and "Note" lines do not count as either side.
   - **Close.** Our reply completes it credited to the sender at the reply time. Pending, Closed or gone closes it as not-work.
   - **Two plain reads, joined in memory.** The nested "first inbound after the last outbound" query was kept out of EF, so the same code runs on SQL Server and on the SQLite tests.
   - **Status:** `TasksHubCrmConversationReplyTests` (1), plus the rule-key test (28 keys); 357/357.
   - **Live on .tm105 (2026-12-12).** The first pass opened 29110 and 29111 (conversations #5 and #6, no owner, queue) and 29112 (#7 Faisal, owner 5, one notice), each a day out. The link opens the thread itself (/Crm/Inbox?id=7, 200, 0 console errors).
   - **Team 10 «فريق المبيعات», created through Tasks → Teams.** Lead Ahmed Zakareya (5) with members Sara Ali (17) and Khaled Hassan (18): the three CRM sales roles. Types: Crm.LeadFirstContact and Crm.ConversationReply. «وزّع الطابور الآن» adopted and handed out the three queued CRM tasks (29104, 29110, 29111). All went to 5, the only member online: the hand-out puts online members first.
   - **Seen on the inbox page and fixed.** The thread's «إغلاق» button was `btn-light-success` (green); it is now `btn-light-primary`, like its «إعادة فتح» twin. It already confirmed through cbConfirm.
42. **Built 2026-12-12, backfilling support tickets that predate the ticket rule:** CrmTicketOpenRule opens a ticket's task from CrmTicket.Created, Assigned or Reopened. Tickets raised before it existed never had the event: seven New/Pending tickets from June and October had no task, while the two from this week did.
   - **`CrmTicketBackfill.cs` feeds the SAME rule.** An open ticket older than an hour with no OPEN task under `TaskProjection:CrmTicket:{id}:` is projected as an in-memory Created envelope carrying its current owner and subject. There is no second rule and no second key shape: the ticket's own Resolved and Assigned events close it like any other.
   - **One task, not two.** The envelope leaves the first-response clock empty, so CrmTicketReplyOpenRule ignores it; a «first reply» task months overdue would only add noise. The deadline is no earlier than two days out; the SLA breach itself stays on the ticket.
   - **A ticket younger than an hour is left to its own Created event,** which may still be in the dispatch queue.
43. **Built 2026-12-12, cashier shifts left open «إقفال وردية مفتوحة»:** closing a shift counts the drawer, posts the variance and prints the Z report. Four shifts had been Open since July and November.
   - **Rule (`PosShiftLeftOpenRules.cs`).** A shift still Open 24 hours after it opened → task for whoever opened it (told once), or the queue. Due a day after opening, or a day from now when that is past.
   - **Close as not-work.** Closing the shift already yields its credited work-done task (PosShiftWorkRule), so crediting this reminder would count one close twice. Pos.ShiftLeftOpen has CountsForProductivity false.
   - **Company.** It comes through terminal → branch, because PosShifts has no CompanyId.
   - **Status:** `TasksHubCrmTicketBackfillTests` (1) and `TasksHubPosShiftLeftOpenTests` (1), plus the rule-key test (29 keys); 354/355. The one failure, `Hr.CrossModuleConversationAuthorityTests.B3`, is a pre-existing finding (CRM ticket read ignores department routing), committed 2026-11-26 and failing alone; it is not this work.
   - **Live (.tm106, 2026-12-12).** Ticket backfill created 7 tasks, 29113-29119. Tickets 10, 13 and 1013 went to their owner, employee 5. Tickets 3, 4, 5 and 7 had no owner and went to the queue. Shift rule created 4 tasks, 29120-29123. Only shift #4 had an opener (employee 5); the rest went to the queue.
   - **Routing, set in the UI (Tasks → Teams).** `Crm.Ticket` was added to the sales team (10) and `Pos.ShiftLeftOpen` to the accounting team (9). «وزّع الطابور الآن» then pulled the teamless open tasks of those types into each team's queue (`AdoptAsync`) and handed them out. Tickets 29113-29116 → employee 5, the only member online. Shifts 29120/29123 → Laila (20) and 29121 → Sara (17). Both queues now show 0 waiting.

### 9.44 Expiring stock batches become a storekeeper's task (2026-12-12)

- **Gap.** /Inventory/ExpiryAlerts and the inventory board SHOW expiring batches; nothing made one anybody's job. Live: a pharmacy batch (باراسيتامول, PARA-2611) expired on 7 Dec with 35 packs still in the store.
- **Rule (`StockBatchExpiryRules.cs`, type `Inventory.ExpiringStock`, CountsForProductivity false).** Per (batch, warehouse) with stock LEFT (the signed sum of its movements, as the board and the pharmacy compute it) and an expiry within 30 days (the ExpiryAlerts default) → «التصرف في دفعة تنتهي صلاحيتها: <item> — <batch> · <warehouse> — تنتهي/انتهت <date>». It goes to the warehouse's KeeperEmployeeId (told once), or the type's queue. Due a week before the expiry, never sooner than 2 days from now. Nothing left in that warehouse → closed as not-work (the emptying movement is the work). Key `TaskProjection:StockBatchExpiry:{batch}:{warehouse}:`. New entity `StockBatch` → /Inventory/ExpiryAlerts?days=60. StockService untouched.
- **Live data note.** No warehouse has a keeper set, so every task queues; route the type to the stores team in Tasks → Teams. 13 of the 14 qualifying batches are the ZZ-/MFGT- test fixtures that CLAUDE.md designates for tests; they get tasks like any other stock (the rule does not know test prefixes, by design).
- **Status.** `TasksHubStockBatchExpiryTests` (1) + rule-key test (30 keys) + registry list. Mutation: removing the rule's own CompanyID filters still passes, because the global company filter and the company-scoped item read also exclude another company's batch. The isolation is layered, not pinned to this line.
- **Live (.tm111, 2026-12-12).** 14 tasks, 29125-29138, as predicted: 13 on fixture items and 29138 on the pharmacy's باراسيتامول PARA-2611. All went to the queue (no keeper). `Inventory.ExpiringStock` was routed to the stores team (8) in Tasks → Teams. «وزّع الطابور الآن» adopted and handed them out by turns: 7 each to employees 19 and 21. The task's link opens /Inventory/ExpiryAlerts?days=60.

## 10. Market comparison and gaps (2026-12-12)

Compared against Asana, ClickUp, monday.com, Odoo 18 Project, ServiceNow AWA, Zoho Projects and Microsoft Planner (web research, 2026-12-12). Each item was checked against the code, not memory.

- **What we have that they mostly do not.** Tasks raised by the ERP's own state across modules (44 rules), each closed automatically when the work is done. Who-did-what is credited from business events, with not-work closures kept out of productivity. Teams by task type, with online-first hand-out and adoption of old tasks. Handover of a long task. Capacity and duration statistics. A local AI. Arabic-first UI.
- **What we have, at par.** Board, list, hub with search, detail with checklist, comments, approvals and hold, dependencies (`TaskDependency`, predecessor), timer and time log, hours report, templates, auto-rules screen, escalation, calendar, notifications, files through the File Manager.
- **Gaps, in build order:**
  1. **Recurring tasks.** None for tasks: `IsScheduled` is the legacy matcher, not a repeat. Odoo, Asana and Planner all have it. **Built 2026-12-12 (§10.2).**
  2. **Tags / labels on tasks.** CORRECTED the same day: the platform already had them (`BL/Platform/TagService.cs`, the `Tags` and `TagAssignments` tables, the /Crm/Tags screen, and Task already a supported type). No task screen used them. **Built 2026-12-12 (§10.1).**
  3. **Sub-tasks.** None; only checklist lines, which carry no assignee, due date or status. **Built 2026-12-12 (§10.3).**
  4. **Followers / watchers on a task.** None. **Built 2026-12-12 (§10.3).**
  5. **Timeline (Gantt) view.** None, though dependencies exist. **Built 2026-12-12 (§10.4).**
  6. **Tasks in the mobile app.** `crossbuy_mobile` has no task screen. Field and warehouse staff cannot see or close their tasks on the phone. Mobile follows the prototype-first, ask-first rule.
  7. **Skill-based routing** (ServiceNow AWA). Routing today is team, task type and who is online.
  8. **Task from a message or mail.** CORRECTED: a task from a message in a record's conversation already existed (`CreateFromMessage`). Mail had none. **Built for mail 2026-12-12 (§10.5).**
  9. **Custom fields per task type.** None. Lower value in an ERP where the record carries the data.
- **Deliberately not pursued.** Goals/OKRs and portfolio boards (project-management territory, not operations). Mirroring CRM Activities as tasks (a second copy of one to-do).

### 10.1 Tags on tasks (2026-12-12)

- **Reuse, not a copy.** The platform tag vocabulary is shared with CRM and curated on /Crm/Tags. No DDL.
- **Task page.** `_TaskTags.cshtml` adds a «الوسوم» row to the Details card. It has an edit modal (theme select2), CB.confirmSave before saving, and the error shown in red under the field. Endpoints are in `TasksController.Tags.cs`: `TaskTags` needs Read on the task; `SetTaskTags` needs Edit on the task. `TagService.SetEntityTagsAsync` makes the three-way company check. At most ten tags per task. An archived tag already on a task stays visible and selectable, so an edit never silently strips it.
- **Hub.** `TaskHubScreen.Build` takes each served task's tags, read in one query (`GetTagsForEntitiesAsync`). It adds a «الوسم» facet and filter, search by tag name, and chips on each row; a chip filters by its tag.
- **Also fixed.** /Crm/Tags add and rename now confirm before saving (`data-cb-confirm`). They used to post straight away.
- **Status.** Test `TasksHubScreenTests.Tags_filter_search_facet_and_chips` added. Live on .tm113: the tags «عاجل» and «صلاحية منتهية» were created on /Crm/Tags and set on task 29138; the hub filter by tag shows it. No console errors.

### 10.2 Recurring tasks (2026-12-12); sub-task and follower schema

- **Schema.** All in `deploy/sql/tasks_hub_slice_003.sql` (SQL-47): idempotent and additive. SHA-256 is `264b7c36…0eadf2`.
  - `TaskRecurrences`: what repeats and when.
  - `TaskItems.ParentTaskId`: for sub-tasks. Its FK refuses a task as its own parent.
  - `EntityFollowers`: for followers.
  - Applied locally on lpc:. to CrossBuyDB2, CrossBuyDev and CrossBuyCert. The PlatformSchemaHistory row was inserted by hand: the script does NOT insert its own row (TARGET, 2026-12-12).
  - **Live (the live server) is NOT applied yet.** It goes through the TARGET tab after the owner approves it.
- **Calendar.** `TaskRecurrenceSchedule` in `TaskRecurrenceRules.cs` has three modes:
  - every N days;
  - every N weeks on chosen weekdays (weeks start on Sunday);
  - every N months on a day of the month. A day past the month's end means the month's last day.
  - There are optional start and end dates.
- **Generator.** `TaskRecurrenceReconcile`, run by the task generator, raises ONE ordinary task per due day through the orchestration path. Assignment, the team queue of the type, the notice, escalation and productivity therefore behave as for any task.
  - The title is «العنوان — اليوم». The due date is the day plus «مهلة الإنجاز» days, at 23:59.
  - The task carries the definition's priority, through the new optional `TaskIntent.Priority`.
  - It is linked as (TaskRecurrence, id) and deduped per day by `TaskProjection:Recurring:{id}:{yyyyMMdd}:`.
  - **No back-fill.** A day the generator did not run is not invented later.
- **Screen.** /Tasks/Recurring (menu: Setup → «المهام المتكررة»). It needs Tasks.Manage for the screen and every save.
  - The list has search and pagination, shows the next date, and counts raised and open tasks.
  - The modal has a frequency picker, weekday chips and a month day. CB.confirmSave runs before saving, and each refusal shows in red under its field. Validation is in `TaskRecurrenceService.SaveAsync`: a new definition cannot start in the past.
  - Pause and resume ask first.
- **Tests.** `TasksHubRecurringTests` covers:
  - the calendar, with clamping and the end date;
  - one task per due day, with priority, link and no back-fill;
  - validation keys;
  - the other-company refusal.
- **Next.** Sub-tasks and followers: §10.3.

### 10.3 Sub-tasks and followers (2026-12-12)

- **Sub-task.** A real task (own assignee, due date, status, timer, comments) whose `TaskItems.ParentTaskId` names a task of the same company.
  - **One level only.** A sub-task takes no sub-tasks.
  - It is created through `TaskService.SaveAsync`, so the events, the assignee's notice and the save rules are the ordinary ones. The parent link is set after.
  - It does NOT inherit the parent's ERP link. A rule that closes the parent by its document must not close the parts.
  - If nobody is chosen, the assignee is the parent's assignee.
  - A closed parent takes no new part.
  - At most 50 sub-tasks per task.
- **Follower.** One row in the platform table `EntityFollowers`, which other modules can reuse later.
  - Following myself needs Read on the task. Adding or removing someone else needs Edit.
  - The follower must be an active employee of the task's company.
  - Following is idempotent: the unique index plus a race catch.
  - At most 30 followers.
  - `TaskNotificationService.SendAsync` adds followers ONLY for outcome events: completed, reopened, cancelled, reassigned, due date moved. They never get the assignee's working notices (assigned, overdue, queued, handover). They still pass the active-employee check, the self-actor skip and the dedup.
- **UI.**
  - `_TaskSubTasks.cshtml`: a card above the tabs, with the list, a progress bar («المكتمل: x من n») and an add modal. On a sub-task, the card instead shows one line back to its parent. A sub-task the caller may not read is listed without a link.
  - `_TaskFollowers.cshtml`: a row in the Details card, with photos, «تابِع / إلغاء المتابعة», and an add-follower modal.
  - Both partials read `/Tasks/TaskRelations` once, through `window.cbTaskRel`.
  - The person picker searches `/Tasks/SearchTaskPeople`: active employees of the company, 20 at a time.
- **Tests.** `TasksHubRelationsTests` covers:
  - one level only;
  - the default assignee;
  - per-field errors;
  - the other-company refusal;
  - the closed-parent refusal;
  - a follower told of completion, not of assignment, and not told after unfollowing.

### 10.4 Timeline (Gantt) view (2026-12-12)

- /Tasks/Timeline (menu: «الجدول الزمني» after «اللوحة») uses the theme's own vis-timeline (`Backend-assets/plugins/custom/vis-timeline`), so there is no CDN.
- **Rows and bars.** One row per person (photo + name). One bar per OPEN task that has a due date, from its creation to its due date.
- **Bar colours.** New: light blue. In progress: brand blue. Waiting for a predecessor: hatched, with the tooltip naming what it waits for. Overdue: danger. Urgent: outlined.
- **Data.** The same authorised read as the list and the board (`GetTasksAsync` → `AuthorizedBaseAsync`), scope mine/all, with search, assignee and priority filters. Capped at the 200 nearest-due tasks, and the screen says so. Tasks with no due date are counted and named, not drawn.
- **Read-only by design.** Moving a due date is an edit with its own notice; it stays in the task form. Clicking a bar opens the task. The view can zoom to a week, a month or a quarter.

### 10.5 A task from a mail (2026-12-12)

- `Views/Shared/_QuickTask.cshtml` is a modal that any element with `data-quick-task` opens, prefilled from `data-title` / `data-source` / `data-source-label`. It posts to `/Tasks/QuickCreate`.
- **Gate and checks.** The Create gate applies. The assignee must be an active employee of the company; an empty assignee means me. The task is created through `TaskService.SaveAsync`.
- **The source is a LINK, never the content.** The task's description says «المصدر: رسالة بريد: subject — /Comm/View/{id}». The assignee may not be allowed to read that mail, and the mail screen keeps answering that. Only a same-site relative path is accepted.
- **Where it is wired.** The mail reading screen (/Comm/View) has «إنشاء مهمة» beside Forward. CORRECTED: chat already had it («Make a task» in a message's menu, and the `/task` command), so with record conversations every place a message lives now makes a task.

### 10.6 Proven on .tm115 (local lpc:. CrossBuyDB2, 2026-12-12)

- **Recurring.** «جرد ثلاجة المطبخ» was created on /Tasks/Recurring: every week on Wednesday and Saturday, assigned to 19, High priority, one day allowed.
  - Saving it raised today's task 29139 at once. The save path now runs the same idempotent reconcile, so nobody waits for the 15-minute tick.
  - Task 29139: «جرد ثلاجة المطبخ — 12 ديسمبر 2026», due 2026-12-13 23:59, linked as (TaskRecurrence, 1). Employee 19 received a task_assigned notice.
  - The empty-form errors showed in red under the title and the weekdays. Each now clears as soon as its field is corrected.
- **Sub-tasks.** 29140 and 29141 were created under 29138 (ParentTaskId = 29138), defaulting to the parent's assignee (21). Each sub-task's page shows «جزء من مهمة» with a link back.
- **Follower.** Employee 5 followed 29138 (one EntityFollowers row).
- **Timeline.** It showed 120 tasks in the "everything I can see" scope, with 80 more that have no due date. Bars are now at least one day long and the default window is two weeks (before: a month, with unreadable 20px bars).
- **Mail → task.** On /Comm/View/2042, «إنشاء مهمة» created 29142 with the description «المصدر: رسالة بريد: … — /Comm/View/2042».
- **Checks.** Zero console errors and zero failed requests.
- **Tests.** 529 of 530 green. The only red is UiConformance's visual-authority baseline, which drifted across inventory, brand, calendar and tasks; re-blessing it is the owner's, in a dedicated commit.
- **NOT live on the live server.** No TARGET tab was open, so slice 003 waits for the owner's word to TARGET.
- **Not built, and why.**
  - Skill routing: there is no skills data anywhere, and employee skills belong to HR, which is TAB-0's.
  - Custom fields per type: low value where the ERP record carries the data.
  - Mobile tasks: need the owner's approval first.
  - (Chat → task: was already built, «Make a task» / `/task`.)

### 10.7 TARGET review of slice 003 (2026-12-12)

- **Slice 002 (TaskHandovers) is NOT live.** Only 001 is. 003 does not depend on 002, but the handover feature fails on live until 002 is applied. Both go to the owner together.
- **The script does not record itself** in PlatformSchemaHistory. TARGET inserts the row by hand after the run.
- **Cross-company parent and cycles.** The DB does not prevent them: the FK is on ID only, and the CHECK blocks only A→A. The ONLY writer of `ParentTaskId` prevents both:
  - `TaskRelationsService.AddSubTaskAsync` sets it once, on a task it has JUST created in the caller's company.
  - The parent is read with `CompanyId == companyId`, so it is in the same company.
  - The parent must itself have no parent (one level), so it can never be a descendant of the new task. A ring cannot form.
  - Nothing else sets the column: neither `TaskService.SaveAsync` nor a bound form, because `TaskSaveInput` has no such field.
  - Any future writer that re-parents an existing task MUST add a same-company check and a walk-up cycle guard.
  - TARGET verified this rebuttal against the code (the single ExecuteUpdate in TaskRelationsService, the company-filtered parent read, the depth refusal, and TasksHubRelationsTests) and withdrew both concerns. **Binding rule:** the change that adds a re-parent path ships with a TasksHubRelationsTests case for cross-company and for cycles.

### 10.8 Slices 002 and 003 are LIVE (2026-12-12)

- The TARGET tab applied `tasks_hub_slice_002.sql` and then `tasks_hub_slice_003.sql` to **CrossBuyDB2 @ the live server**, on the owner's direct word in that tab.
- Each file's hash was checked just before its run. Both ran with `sqlcmd -I -b` and exit 0.
- Both were run a second time, again exit 0, with nothing duplicated.
- TARGET verified all 17 objects from the sys catalogs.
- Both filtered indexes were built WITH their filters, so «one open handover per task» is enforced by the live database itself.
- The PlatformSchemaHistory rows for 002 and 003 were inserted by hand, guarded by NOT EXISTS.
- No existing row was touched: TaskItems still has 725 rows, none with a parent.
- **Handover, sub-tasks, recurrence and followers now work on live.**

### 10.9 Tasks on the mobile app (2026-12-12)

The owner approved the prototype (`design-output/executive-prototype`, pages tasks · tasks-queue · tasks-follow · task · task-new) with «موافق», then said «كمل بدون توقف».

- **Server: `Controllers/Api/TasksApiController.cs`** (`api/tasks`; JWT, or the browser cookie, like the mail API). It adds no rules of its own:
  - Every action asks `ITasksAccessService` the same question the web controller asks.
  - The work is done by the existing services: TaskService, TaskAssignmentService (claim), TaskRelationsService (sub-tasks, follow myself), TimesheetService (timer), TaskService.RequestHoldAsync (pause request), TaskHandoverService, the communication platform's comments, and TaskRecurrenceService plus the reconcile (repeat, which needs Manage).
  - Queue and followed rows are filtered through the Read row rule one by one.
  - Endpoints:
    - `summary`
    - `list?tab=mine|queue|follow&q=`
    - `{id}`
    - `{id}/comments`
    - POST `{id}/status|claim|follow|subtasks|timer|hold|handover`
    - `{id}/handover-candidates`
    - `people?q=`
    - POST `create`
  - The «Source: label — /path» line is now one shared helper, `TasksController.SourceLine`, used by both the web QuickCreate and the API.
- **App (`crossbuy_mobile`):**
  - `lib/services/tasks_api.dart` and `lib/screens/tasks/tasks_screen.dart`.
  - Screens: TasksScreen (summary card; mine · team queue with «استلمها» · following), TaskScreen, TaskNewScreen.
  - TaskScreen shows the data, the parent, the source, a live timer, sub-tasks with progress and an add sheet, followers with follow/unfollow, the last comment with the full list, and the actions start/done, claim, hand over (lightest load first, note of at least 10 characters) and pause.
  - TaskNewScreen offers once / daily / weekly / monthly only to Manage, and shows the mail source when opened from a message.
  - The mail read screen gained «إنشاء مهمة», which opens TaskNewScreen with the message's subject and its `/Comm/View/{id}` link.
  - Every write asks first in the app's own dialog. Every rule shows in red under its field.
- **The Workspaces tile** goes in `lib/screens/apps_tab.dart`, which is TAB-0's shared file. Its line was handed over, not edited in:
  `(Lu.listChecks, 'المهام', 'Tasks', 'مهامي · طابور الفريق', 'Mine · the team queue', (c) => const TasksScreen()),` plus `import 'tasks/tasks_screen.dart';`.
- **Left out of the prototype on purpose:**
  - The queue's «الحاضرون الآن» strip: the API knows company presence, not team presence.
  - The «متوسط الإنجاز» figure: there is no agreed definition yet.
- **Proven 2026-12-12** on :7183 .tm118, local lpc:. CrossBuyDB2. The app was built for the web from a scratch copy of `crossbuy_mobile` carrying the tile line, then driven headless as Admin (employee 5):
  - Summary: open 39 · today 4 · overdue 9 · following 1. The queue is honestly empty, because Admin's teams 2 and 10 have no unclaimed task.
  - Following → 29138 shows its 2 sub-tasks, the system-source card and the follower.
  - New task: the empty title shows its rule in red under the field; confirming created **29144**.
  - On 29144: start work → InProgress; the timer → **TimesheetEntries 6666** (Source Timer, 15:38:55–15:39:32); the sub-task → **29145** (ParentTaskId 29144).
  - The handover sheet lists colleagues with their open tasks; the pause sheet shows «اكتب سبب التعليق.» in red.
  - 29143 is a probe artifact: headless typing lost its first letters.
- **The tile is NOT yet in `apps_tab.dart`:** an edit to TAB-0's shared file was refused. It waits for TAB-0 or the owner's word. Until then the screens are reachable only through the mail «إنشاء مهمة» button, which opens the new-task form.
- **Tile added 2026-12-12** to `lib/screens/apps_tab.dart` on the owner's direct word («تاب 0 تم اغلاقه انت كمل»): two lines, the import and the «المهام» entry before «البريد». `flutter analyze lib` reports no issues.

### 10.10 Skill-based routing (2026-12-12)

The owner asked «المهارة على حسب إيه، التقييم مثلًا؟». The answer, which he approved («تمام ابدا ولا تتوقف»): mostly from the work itself, not from the appraisal.

- **Where a skill comes from** (`BL/TasksHub/TaskSkillService.cs`, `TaskSkillRouting`):
  1. **Experience.** The person's finished tasks of the same type in the last 365 days (read live from TaskItems, at most the newest 5000), and how many were done by their due time. Completion is UTC and the due date is the company's wall clock, so completion is turned to local time before comparing.
  2. **Training.** A training course linked to the type (`TaskTypeCourses`) that the person COMPLETED (`TrainingEnrollments.Status = Completed`, HR's table, read only).
  3. **Appraisal.** The latest submitted appraisal's TotalScore. Its criteria are general («الجودة»، «الإنتاجية»), so it **never qualifies anyone**; it only breaks a tie.
  4. **The manager's word** (`TaskSkills`), which overrides the rest. **Qualified** makes someone fit with no record. **Excluded** keeps the type away from them, even with nine finished tasks.
- **Qualified** = the manager said so, or (not excluded and (did the type before, or completed a linked course)).
- **The pick** (new team mode **«حسب المهارة» `Skill`**):
  - Never an excluded member.
  - The qualified members when there are any; otherwise everyone not excluded. A new type must not stall: somebody does it first, and that is how experience starts.
  - Then: online first, then the fewest open tasks, then the experience score, then the appraisal, then the lowest id.
  - No type → plain least load. Everyone excluded → nobody is guessed, and the task queues.
- **One rule on every path:**
  - `TaskAssignmentService.PickMemberAsync(…, taskTypeCode)` (hand to team, and the hourly queue sweep, which now passes the task's type).
  - `TaskOrchestrationService`: a task a rule raises into a Skill-mode team is assigned AT ONCE to the best fit. The team stays on the row, and the assignee is told, not the whole team. With nobody eligible it queues exactly as before. Teams in the other modes are unchanged.
- **Screen `/Tasks/Skills`** (menu «المهارات», Tasks.Manage for the screen and every POST):
  - Choose a type, and see its team and the team's mode. A notice links to Teams when the mode is not Skill.
  - Switch the qualifying courses on and off.
  - The people table (search, pages of 20): members of the type's team, anyone who did it, anyone marked, anyone trained. Each shows done / on-time % / course / appraisal / status with its reason («مؤهل بخبرته»، «مؤهل بدورته»، «مؤهل بقرار المدير»، «مستبعد بقرار المدير»).
  - «القرار» opens the manager's-word form.
  - Every save asks first; every refusal is red under its field.
- `/Tasks/Teams` offers the fourth mode, with its explanation.
- **Schema: `deploy/sql/tasks_hub_slice_004.sql`** (SQL-48). It adds `TaskSkills` (unique company+type+person; CHECK Stance) and `TaskTypeCourses` (unique company+type+course), and re-creates `CK_TaskTeams_Mode` with 'Skill' (only while it lacks it).
  - Applied twice each, exit 0, to lpc:. CrossBuyDB2, CrossBuyDev and CrossBuyCert, with the history row inserted by hand (hash c9dfcc82…).
  - **Not live:** it goes through the TARGET tab on the owner's direct word.
- **AI tab:** told about the new mode (its TasksTeamsPage ModeText needs a Skill arm, which is its file), the read `TaskSkillRouting.FitAsync`, and the screen.
- **Proof (2026-12-13):**
  - Tests: TasksHub + Orchestration + Stage1DiWiring, 248/248 green (build .tm132). This includes the five new facts in `TasksHubSkillTests`.
  - Screen: `/Tasks/Skills` was driven in Arabic on :7183 with 0 console errors (team 10 switched to Skill; Khaled marked Qualified by the manager).
  - End to end: a daily recurring task of type Crm.Ticket was created into team 10 through `/Tasks/Recurring`. Task 29146 was routed at once to employee 5, who is qualified by experience, online, and owns the team (no queue wait).
  - The AI tab added the Skill arm to TasksTeamsPage.
- **LIVE (2026-12-13 04:34).** TARGET applied slice 004 on the live server on the owner's direct word: exit 0; a re-run was idempotent; CK_TaskTeams_Mode is back enabled and trusted; the history row was inserted by hand.
  - TARGET's caution for the future: widening a CHECK by DROP then ADD in two batches leaves a window with no constraint. On a table with rows, do it in one transaction, or add the new constraint under a new name and then drop the old one.
- **Company integrity without FKs.** `TaskSkills.TaskTypeCode` and `TaskTypeCourses.CourseId` carry no FK. `TaskSkillService` is the only writer, and it checks that the type, the employee and the course belong to the caller's company before every write. This is the same shape as `ParentTaskId` (§10.7). Any future writer MUST keep these checks.

### 10.11 The remaining items, in order (owner 2026-12-13: «كمل باقي المهام بس رتبها الاول»)

Each item was checked against the code before it was listed. Two were already built: the first-reply task on a ticket (`CrmTicketReplyOpenRule`, which the §9 note still listed as missing) and capacity per person (the roster, else 480).

1. **A kitchen shortage closes itself when restocked** (`KitchenRestockReconcile`, hourly in TaskGeneratorHostedService, read-only).
   - **When it closes:** an open «نقص مكوّن في المطبخ» task closes once BOTH hold:
     - an INBOUND movement of that item into that warehouse was posted at or after the task opened;
     - the warehouse's StockBalance is above zero now.
   - **Who gets the credit:**
     - the movement's author, when CreatedBy names an employee of the same company (an employee id, or their UserId);
     - otherwise nobody, and the close does not count. 111 of 135 inbound rows on DB2 carry no author, and a guessed name would be false history.
   - **What does not close it:** stock that came in before the shortage, or stock that came in and ran out again.
   - **Test:** `TasksHubKitchenRestockTests`.
2. **Hold time leaves the durations** (`TaskHoldTime`; DurationBasis `WallClock` → `ExcludingHold`).
   - **What is taken out:** the time between Task.HoldApproved and Task.HoldResumed in BusinessEvents. It comes out of BOTH sides together: the finished samples behind a baseline, and the elapsed time of an open task (stats, overrun and the hub read rows).
   - **Edge cases:**
     - A task completed while held has no resume, so its hold runs to the end.
     - A hold older than the events counts from HoldApprovedAtUtc.
   - **Data:** DB2 has never had a hold (0 events), so no number on it moves today.
   - **Test:** `TasksHubHoldTimeTests`.
   - The AI tab was told: the basis string changed.
3. **Custom fields per task type** (slice 005 = SQL-49; `TaskFieldService`; `/Tasks/Fields`; an «بيانات إضافية» card on the task page).
   - **No second copy:** they are CRM's own user-defined fields (CrmCustomFields/Values, saved through `ICrmCustomFieldService`) with EntityType `Task`. The one new column, `CrmCustomFields.Scope`, holds the task type, and null means every task.
   - **CRM is untouched:** the CRM fields screen (no type asked) never lists task fields.
   - **Validation:** each value is checked against its field (required, number, yyyy-MM-dd date, an option from the list; an English pick is stored as its Arabic twin). Each refusal is keyed `f{id}` and shown in red under its control. Nothing is saved while any value is wrong.
   - **Gates:** Manage for definitions; Read and Edit on the task for values (the same gates as tags).
   - **Test:** `TasksHubFieldTests`.
   - **LIVE ORDER MATTERS:** the model now maps `Scope`, so every CRM custom-field read on a database without the column fails. Slice 005 must reach live BEFORE this code does.
- **Tests:** 738 of 740 pass across TasksHub, Orchestration, Stage1DiWiring and Crm (.tm135). The 2 failures are CRM-authority guards in code unchanged since 2026-11-26 (`CrmAccessService`), not this work. They were reported to the AI tab.
- **Fix found by this round's browser proof (2026-12-13): recurring occurrences were unreadable.**
  - **Symptom:** task 29146 (an occurrence, linked to TaskRecurrence #2) returned 403 to Admin, its own assignee.
  - **Cause:** `TasksPermissionAdapter.BuildTarget` forwarded EVERY Tasks-scope id as a TaskId. So the linked-record gate "may I view recurrence #2" asked "may I read TASK #2", an unrelated task.
  - **Fix:**
    - A TaskRecurrence id is no longer forwarded as a TaskId. Every other code forwards exactly as before; `BatchCAdapterForwardingTests` still pins "TaskItem".
    - `TasksAccessService` skips the linked-record gate for TaskRecurrence only. The definition adds no confidentiality, so the occurrence follows its own row rule.
  - **Test:** `TasksHubRecurrenceReadTests` (assignee yes, stranger no, a SalesInvoice link still gates, the provider is never asked about the recurrence). It was proven to fail without the fix.
  - Also updated: the agreed Tasks sidebar test now has 14 rows (Timeline, Recurring tasks, Skills, Custom fields).
- **Browser proof (.tm121, Arabic, 0 console errors):**
  - /Tasks/Fields: two fields created, «رقم طلب العميل» (support tickets, required) and «قناة الطلب» (every task, a list). An empty name was refused in red under its field.
  - Task 29119: the card showed both fields, and an empty save put «هذا الحقل مطلوب.» under the required one. Saving «بريد» and «REQ-4471» stored them.
  - Screenshots: fd-*.png.
  - Proven on my own instance :7193 (build .tm137, stopped afterwards): /Tasks/Detail/29146 now answers 200 (was 403) and shows its card.

### 10.12 The weaknesses of the evaluation (owner 2026-12-13: «سيبك من الربط الان لكن اشتغل علي نقاط الضعف»)

Integrations are set aside. The three weaknesses that code can close are now closed (slice 006 = SQL-50, local only):

1. **A cap on each member's open work** (`TaskTeams.MaxOpenPerMember`; `TaskTeamCapacity.FreeMembersAsync`; ServiceNow AWA's "capacity").
   - **One rule on every hand-out path:**
     - a manual hand-to-team, and the queue sweep (both go through `PickMemberAsync`);
     - a system task routed by skill on arrival (`TaskOrchestrationService`).
   - **Who counts as full:** a member whose open (not Done) tasks reach the cap is skipped.
   - **When everyone is full:** the task waits in the team queue. After a full day the existing sweep gives it to the team's LEAD (the manager), never to a full member.
   - **Screen:** a field on the Teams form (empty = no cap). The list shows «حتى N مهمة مفتوحة للعضو». A wrong value (not a whole number from 1 to 500) is refused in red under the field.
2. **Skill levels and expiry** (`TaskSkills.Level/ValidUntil`, `TaskTypes.MinSkillLevel`, `TaskTypeCourses.ValidMonths`).
   - **Level:** 1 مبتدئ, 2 متمكّن, 3 خبير. A level the manager sets on a «مؤهل» word wins. Otherwise it is derived from the record:
     - 20 or more finished with 80% or more on time → خبير;
     - 5 or more finished → متمكّن;
     - any other qualified person → مبتدئ.
   - **Expiry of the manager's word:** the word may carry a date. After that day it is ignored as if never given; this works both ways (a lapsed «مستبعد» no longer excludes).
   - **Course validity:** a course link may carry a number of months. A completion older than that, or one with no completion date, no longer qualifies; the screen shows «انتهت صلاحيتها».
   - **Minimum level per type:** the pick keeps only people at or above it. When nobody reaches it, the task is NOT given to a weaker member: it waits (and after a day goes to the lead).
   - **Pick order:** online, least load, then the higher level, then the experience score.
   - **Screen (Skills):** a «المستوى» column; level and «ساري حتى» (flatpickr, today or later) in the decision modal; a validity in months per linked course; «أقل مستوى يحتاجه هذا النوع» with its own save. Every save asks first; each refusal is shown in red under its own control.
3. **A task type's own stages** (new table `TaskTypeStages`; `TaskItems.StageCode`; `TaskStageService`; `/Tasks/Stages`; a «مرحلة العمل» card on the task page; Zoho Blueprint / Jira workflow).
   - **Category:** each stage means one of the three statuses (New, InProgress, Done). A move changes the status through `TaskService.ChangeStatusAsync`, the one status path, so Done-based rules, reports, durations, notifications and events all still fire.
   - **NextCodes:** the stages a task may move to next (empty = any). The card offers only those, and the server refuses anything else.
     - Done → a New stage is refused up front: a done task reopens into an in-progress stage.
     - A status changed some other way (the list dropdown, a rule) that no longer matches the stage shows no current stage. The stage never contradicts the status.
   - **Event:** each move records the new event `Task.StageChanged` (who, from, to). It is presented in `TimelineEventPresenter` in the same change, with «نقل المرحلة» in who-did-what.
   - **Rules on stages:**
     - The code is fixed once created.
     - A stage with open tasks in it cannot be switched off.
     - At most 30 stages per type.
   - **No stages:** a type with no stages keeps the three plain statuses, and the card stays hidden.
   - **Menu:** «مراحل العمل» was added under Setup, so the agreed sidebar test now counts 15 rows.
- **Gates:** Manage for every definition screen; Read and Edit on the task for its stage (the same right the status dropdown and the board drag need).
- **LIVE ORDER MATTERS:** the model maps every column of slices 005 and 006, so both must reach live BEFORE this code does.
- **LIVE (2026-12-13 07:40):** TARGET applied slices 005 and 006 to the live server on the owner's word.
  - Each ran twice with exit 0. All 9 objects and 5 trusted CHECKs were verified, and the 725 existing tasks were untouched.
  - The Tasks hub schema is live through slice 006.
- **Corrections recorded at apply time (the applied scripts are left unedited, so their recorded hashes stay true):**
  - `CrmCustomFields.EntityType` is **nvarchar(20)** on live, not 40 as slice 005's header says. 'Task' fits, but size any future EntityType value against 20.
  - Slice 006's CHECK guards test the constraint name without `parent_object_id`. It is safe here because the names were verified unused, but every future slice pins the parent, as 002–004 do.
- **Why custom fields reuse CRM's tables (§10.11):** the owner's standing rule is no second copies. A parallel `TaskCustomFields` table would split one feature into two; do not add one.
- **Tests:**
  - `TasksHubWeaknessRoundTests` (9 tests) together with `TasksHubSkillTests`: 15 of 15 pass.
  - Broad filter (TasksHub, Orchestration, Timeline, navigation, DI, vocabulary, adapters): 513 of 519 pass (.tm138). The 6 failures are the old portal-tile tests (`PortalController`, unchanged since 2026-11-26), not this work.
- **Browser proof (my own :7193, .tm138, Arabic, 0 console errors; the instance was stopped afterwards):**
  - Team 10: a cap of «0» was refused in red; a cap of 3 was saved.
  - Khaled: «مؤهل», خبير, until 2027-06-30. The support-ticket type now needs at least متمكّن.
  - Four stages were built for support tickets: استلام الطلب → تشخيص المشكلة → المعالجة / إغلاق التذكرة.
  - Task 29119 was moved to استلام then تشخيص. Its status became InProgress through the status path, and BusinessEvents shows Task.StageChanged, Task.StatusChanged, Task.StageChanged.
  - Screenshots: wk-*.png.

### 10.13 Bulk actions and saved views on the task list (owner 2026-12-13: «موافق», item 4 of the market-gap order 4 → 3 → 2 → 1)

The market review found two list gaps that Asana, ClickUp, Jira and monday.com all cover: changing many tasks at once, and getting a set of filters back in one click.

**Bulk actions** (`BL/TasksHub/TaskBulkService.cs`, `POST /Tasks/BulkUpdate`; no schema):
- **The bar.** A checkbox column and a select-all on `/Tasks/Index` and `/Tasks/All` open a bar with one action (status | priority | assignee | due date) and its value. The value controls are select2 and flatpickr (no past dates; empty clears the due date).
- **Confirmation.** CB.confirmSave names the count and the value before anything is sent.
- **Authorisation.** Every task is authorised on **its own row** with the right the change needs, asked exactly as the row menu and the edit form ask:
  - status → Complete when finishing, Reopen when leaving Done, Edit otherwise;
  - assignee → **Reassign** (never the assignee handing their own work on);
  - priority and due date → Edit.
- **Status** goes through `TaskService.ChangeStatusAsync`, the one status path. Transitions, holds, start/finish stamps, events and notifications are the same as from the row.
- **Assignee and due date** record the same events (Task.Reassigned / Task.Assigned / Task.DueDateChanged) and send the same post-commit notifications as the edit form, through the same publisher and notifier. One correlation id spans the whole run.
- **One task at a time.** Each task commits on its own, so a refused task never rolls back the others.
- **The answer** counts changed / already-had-that-value / refused, and lists every refused task with its reason **in red under the bar** (never a toast).
- **Up front.** Nothing selected, more than 200 tasks, an unknown action, or a bad value (unknown status/priority, an employee outside the company, a past or malformed date) changes nothing and names its field.
- **Priority.** A priority change records no event; this is the same as the single edit form today.

**Saved views** (`BL/TasksHub/TaskSavedViewService.cs`, slice 007 = `deploy/sql/tasks_hub_slice_007.sql`, table `TaskSavedViews`):
- **Saving.** «حفظ العرض الحالي» names the filters on screen: the tab, search, assignee, status, priority and sort. Saving again under the same name updates that view.
- **The strip.** Saved views show as chips above the list. Each chip's menu offers «اجعله الافتراضي» and «حذف العرض» (themed confirm). Removal is soft (DeletedAt).
- **Personal.** Every read and write is pinned to (company, employee); nobody else lists, applies, changes or removes a view. The endpoints ask the Tasks module's Read right (CBA001), which is the right the list itself rests on.
- **Validation.** A view stores only the list's own parameters, checked against the list's vocabulary. Applying one is an ordinary list URL, so the list's read authorisation still decides the rows: a view never widens what someone may read.
- **The default.** One default per list (mine / all). Opening the list **bare** (no parameter) redirects to it; any tab or filter link carries parameters and is not redirected.
- **Limits.** A name is up to 60 characters; an employee keeps up to 30 views.

**Tests:** `CrossBuy.Tests/TasksHubBulkAndViewsTests.cs` (7). They cover:
- the right per change, and that it is asked per task;
- refused and other-company tasks untouched while the rest change;
- the status path and the Done→New refusal;
- the Reassigned / DueDateChanged events under one correlation, and clearing the due date;
- field-named refusals that change nothing;
- views being personal, validated, updated by name and soft-removed;
- one default per list.

With TaskMutationAuthorization and Stage1DiWiring: 35/35.

**Browser proof** (my own :7193, build .tm140, Arabic, 0 console errors; local lpc:. CrossBuyDB2):
- Three ZZ-bulk tasks were seeded through `/Tasks/Save`.
- Select-all → «3 مهمة محددة». Apply with no action → «اختر الإجراء.» in red under the field.
- Priority → Urgent on 3 after the confirm naming the count.
- One task → Done. Then all → New: «تغيّرت 0 مهمة، وكانت 2 على القيمة نفسها، ولم تتغيّر 1: #29155 … لا يمكن نقل المهمة من «مكتملة» إلى «جديدة» مباشرة.» in red.
- Saved view: an empty name was refused under the field. It was then saved as the default; the bare `/Tasks/Index` opened `?q=…&priority=Urgent&sv=1`. Removed through its menu.
- The DB shows the 3 tasks Urgent, #29155 Done, the events Created/Assigned ×3 + StatusChanged/Completed ×1, and the view row with DeletedAt set.
- Screenshots: bk-*.png.

**Slice 007:**
- PARSEONLY clean; dry run on CrossBuyDev twice under a rolled-back transaction (14 columns, 2 indexes, nothing left after).
- Applied twice each to CrossBuyDB2, CrossBuyDev and CrossBuyCert on lpc:.; PlatformSchemaHistory DB2 ID 2024; sha256 3ec84d07…; registry SQL-55.
- **LIVE 2026-12-13 10:32** (server-local) on the live server, applied by TARGET on the owner's direct word. The hash was re-verified, the file was run twice, and the catalog was checked (14 columns, 2 indexes, trusted CHECK). TaskItems held 725 rows before and after; PlatformSchemaHistory ID 2033. The file is committed alone as 787ba605.
- **TARGET's review notes**, taken up in slice 008: a DB guard for one default per list (UX_TaskSavedViews_OneDefault), a CreatedAt default, QUOTED_IDENTIFIER set inside the file, and the no-transaction failure mode stated in the header. The service now clears the old default with a tracked save BEFORE writing the new one; an earlier ExecuteUpdate left a stale tracked row that a later save skipped, and a test caught it.

### 10.14 Working hours, weekends and holidays in deadlines and escalation (owner 2026-12-13: «موافق», item 3)

Jira, ServiceNow and Zendesk all count deadlines and SLAs in a **business calendar**. Before this, every task deadline and every escalation here counted plain calendar time. A task due on Thursday was escalated to the manager on Friday, and a generated task could fall due on an Eid holiday.

**One calendar, three sources, none copied** (`BL/TasksHub/TaskWorkCalendar.cs`):
- **Hours and zone.** The working day's start and end, and the zone they are read in, come from the new table `TaskWorkCalendarSettings` (slice 008). It has one row per company and is edited at `/Tasks/WorkCalendar` (Tasks.Manage).
- **Weekly rest days.** These come from the company's **HR rule pack** (`HrRules.Weekend`), the same list leave and payroll read. The screen shows them with a link to `/Admin/HrRules`.
- **Holidays.** These come from **`OfficialHolidays`**, one-off or recurring every year, the same rows the HR holiday screen keeps. The screen lists the coming year's holidays (search + pages) with a link to `/Admin/HolidaysList`.
- **Off is the old behaviour.** No row, or IsEnabled = false, is plain calendar time: every method returns exactly what the code computed before. A zone that does not resolve on the server also makes the calendar off, so a background sweep never crashes over it.

**Where it applies.** The same rule is used everywhere through one static loader, so no constructor changed:

| Where | Counted in | How |
|---|---|---|
| A generated task's deadline from the work-policy offset (`TaskOrchestrationService`) | working days | `AddWorkingDays(occurred, offset)`; a source's **own** date (a VAT deadline, a promised date) is never moved |
| A recurring task's «due after N days» | working days | new `TaskIntent.DueAfterWorkingDays` (null = the source's own date) |
| Escalation grace to the manager (`TaskEscalationService`, sweep **and** the screens' state) | working hours | the threshold instant becomes `WorkingHoursBefore(now, GraceHours)`; the eligibility SQL is unchanged |
| A team queue's wait before hand-out (`TaskQueueSweepService`) | working hours | same, `WorkingHoursBefore(now, WaitHours)` |

**The task form.** The due-date box in the task modal was a browser-native `type="date"`; it is now the theme's flatpickr. When the calendar is on, choosing a rest day shows a hint under the field, for example «هذا اليوم عطلة أسبوعية (الجمعة)؛ أقرب يوم عمل 2026-12-20.» It is a hint, not a refusal. The date inside the sentence is an LTR isolate, or it reads 20-12-2026. The hint is served by `GET /Tasks/WorkDay?date=` (Tasks Read).

**Not changed, on purpose:**
- the overdue flag itself: a task is late the moment its due passes;
- the «time left» column;
- CRM's own ticket SLA stamping (CrmService, another tab's file);
- dates a source supplies.

**Tests:** `CrossBuy.Tests/TasksHubWorkCalendarTests.cs` (7). They cover:
- working days skipping the weekend, a one-off holiday and a recurring one in another year;
- off = plain time;
- working hours in the company zone across a weekend and a holiday, with `WorkingHoursBefore` as the exact inverse of `WorkingHoursBetween`;
- the loader reading the HR default weekend and only this company's holidays;
- bad settings refused under their fields;
- a recurring task due after 1 day from Thursday landing on Sunday;
- escalation state Overdue (calendar on) vs EscalationPending (off) for the same task 50 hours late.

The escalation test does **not** swap the global clock `TaskCalendarTime.UtcNow`: a first version did and raced `TaskEscalationRuleTests` running in parallel. It now makes the days around the real "now" holidays.

**Browser proof** (my own :7193, build .tm141, Arabic, 0 console errors; local lpc:. CrossBuyDB2):
- The screen shows «متوقف», the weekend «السبت، الجمعة» from HR, and 9 holidays in the coming year.
- End 07:00 before start 08:00 → «نهاية الدوام بعد بدايته في اليوم نفسه.» in red under the field.
- Switched on 08:00–16:00 Kuwait after a confirm that names the hours, the zone and the effect → «مُفعّل».
- The task modal on Friday 2026-12-18 shows the hint naming Sunday 2026-12-20.
- Then switched **off** again on the shared local database; the row reads IsEnabled 0, updated by employee 5.
- Screenshots: wc-*.png.

**Slice 008:**
- Adds TaskWorkCalendarSettings, plus UX_TaskSavedViews_OneDefault and DF_TaskSavedViews_CreatedAt from TARGET's review.
- PARSEONLY clean; dry run on CrossBuyDev twice under a rolled-back transaction.
- Applied twice each on CrossBuyDB2, CrossBuyDev and CrossBuyCert (lpc:.); PlatformSchemaHistory DB2 ID 2025; sha256 5a1fbbef…; registry SQL-56; committed alone as cfc35373.
- **LIVE 2026-12-13 11:15** (the live server, CrossBuyDB2) via TARGET on the owner's direct word; hash re-verified before the run; PlatformSchemaHistory ID 2036. TARGET read every expected object from the catalog (9 columns, 5 defaults, CK trusted, both unique indexes) and proved the re-run created nothing. TaskSavedViews 0 / TaskItems 725 before and after. The feature stays **off** on live until a company's settings row exists.

### 10.15 Request forms: staff and customers ask for work (owner 2026-12-13: «موافق», item 2)

**What.** A manager opens a task type for requests under Tasks → Setup → «أنواع المهام» (`/Tasks/RequestTypes`, Tasks.Manage).
- **Staff:** any employee who uses Tasks asks for an open type under Tasks → «طلب خدمة» (`/Tasks/RequestService`, module Read).
- **Customers:** if the type is also opened to customers, a customer asks for it from the client portal → «طلباتي» (`/ClientPortal/Requests`).
- **The task:** each request is stored in `TaskRequests` and raises ONE task through orchestration (`TaskRequestRule`, key `TaskProjection:Request:{id}:`). So the type's default team queue, skill routing, the deadline policy (working days when §10.14 is on), escalation and productivity all apply. Linked back as (`TaskRequest`, id).

**Rules.**
- A request may name only an OPEN type. The task goes to the type's team, never to a person the requester picks.
- Portal open implies internal open: a customer may never ask for what staff cannot.
- A switched-off type cannot be opened for requests.
- Internal requester = the task's creator. They pressed the button, so they can read the task and get the completion notice.
- A portal request has creator 0. The customer reads only their request row (subject, type, date, status, due date), never the internal task. The company and the customer come from the `PortalContext`.
- Custom fields (§10.11) are asked on the internal form only, validated by the ONE check the task's field card uses (`TaskFieldService.Check`). The portal asks for subject and details only: a company's fields may be internal.
- Limits: 30 requests a day per employee, 10 per portal login.
- One transaction for the request, its task and the field values.
- `EntityRegistry.IsTasksOwnEntity` (recurrence + request) replaces the two separate recurrence exceptions in `TasksAccessService` and the Tasks permission adapter.

**Slice 009 (SQL-58).**
- Adds `TaskTypes.IsRequestable`, `IsPortalRequestable` (BIT NOT NULL DEFAULT 0, so nothing opens by itself) and `RequestHintAr/En`.
- Adds the table `TaskRequests`, with `CK_TaskRequests_Channel`, `CK_TaskRequests_Who` and two filtered indexes.
- PARSEONLY clean; rolled-back dry run on CrossBuyDev; applied twice each on CrossBuyDB2/Dev/Cert (lpc:.), local history ID 2026, sha256 cac0cd42….
- **LIVE 2026-12-13 13:14** via TARGET on the owner's word («نعم»), live history ID 2040. TARGET checked every object in the catalog and proved the re-run created nothing. TaskItems 725 before and after.
- **Live has 0 TaskTypes rows**: the request form offers nothing until types exist and a manager opens them. That is a configuration step, like the §10.14 calendar row.
- TARGET's review: a composite FK from TaskRequests(CompanyId, TaskTypeCode) to TaskTypes(CompanyId, Code) is cheap while the table is empty. Taken for the next slice (010). The service already refuses any type that is not open.
- **Slice 010 built 2026-12-14** (`tasks_hub_slice_010.sql`, committed alone as 83c6256a, sha256 736009a9…): `FK_TaskRequests_TaskTypes`, NO ACTION, WITH CHECK. It THROWs with no change on an orphan, never NOCHECK. Applied locally (DB2 history 2027, Dev, Cert, trusted). **LIVE 2026-12-14** via TARGET on the owner's word, live history 2043.

**Tests:** `TasksHubRequestTests` (6), plus the rule-key length test and the registry count.

### 10.16 My daily log (owner 2026-12-13: «انا كمستخدم لو محتاج اشوف ال time sheet ال تم خلال اليوم ال هو اصلا اتوماتيك المفروض اقدر»)

**The gap.** The hours report reads `TimesheetEntries` only (timer + manual). The work the system records BY ITSELF had no daily view: tasks raised as done from the operation (`Origin = WorkDone`) and tasks a person finished. Locally, Admin had 8 tasks done on 2026-12-13 and only 6 timesheet entries company-wide.

**What.** Tasks → «سجلّي اليومي» (`/Tasks/DayLog`). One person, one day (the company's working-time zone), in time order:
- **Auto items:** tasks the person completed that day, each on ONE stated basis:
  - **Measured:** start → completion inside the day, less hold time (`TaskHoldTime`, the productivity basis).
  - **Standard:** no start, and the type has a standard time (`TaskTypes.ManualTargetMinutes`, now editable on «أنواع المهام»). Shown as an ESTIMATE.
  - **None:** listed with its time and «بلا مدة مسجّلة».
  - Most operation-recorded work carries only the moment it was done. Counting from `CreatedAt` would invent hours, so it is not done.
- **Timer and manual** entries; a running timer counts up to now.
- **No double count:** a task with timer/manual time that day counts that time; its automatic duration is shown but not added.
- **Totals:** Actual = Measured + Timer/manual; the Standard estimate is shown apart and never inside Actual.
- **Who sees what:** own day for everyone; any employee for Tasks.Manage (the hours-report rule).
- **On the screen:** search, pages, previous/next day, flatpickr, and the person's photo.
- **A task started and finished in the same second** shows «أقل من دقيقة» (under a minute). The «counted in the timer» badge appears only when timer time really exists; it was mislabelled before the 2026-12-14 browser proof caught it.

**Tests:** `TasksHubDayLogTests` (3): bases and totals; midnight clipping; another person or day excluded; hold time; running timer; company isolation.

### 10.17 Automation rules — «when → if → then» (market gap #1; owner 2026-12-13 «موافق» to the order 4 → 3 → 2 → 1)

**What the manager builds** (Setup → «قواعد الأتمتة», Tasks.Manage): a rule with a fixed shape:
- **When:** a task is created, its status changes (optionally to a given status), it is completed, it becomes overdue, or it is assigned (assigned, reassigned, sent to a team, claimed).
- **If** (optional, all must match): task type, priority, team.
- **Then** (at least one): set the status; set the priority; assign to a person; due in N working days (the §10.14 calendar, 0 = today or the next working day); notify a person.
- The screen shows the rule as one plain sentence while it is being written, and the confirm dialog repeats that sentence. Errors appear under each field. The rule list and the run log both have search and pages.

**Why a fixed shape, not JSON:** every value can be checked against the company before saving (type, team and employees exist; statuses and priorities from the tables), and the database enforces the same rules (CHECKs: known trigger, at least one action, a status condition only on «status changes», 0–365 days).

**Where rules run — two entry points, one engine (`TaskAutomationService.RunForEventAsync`):**
- `TaskAutomationConsumer` is the **fifth outbox consumer** (`BusinessEventConsumers.TaskAutomation`). It takes Task.* events only; every other event returns before any query. It is separate from TaskOrchestration on purpose, because TaskOrchestration never consumes Task.* events. It runs in `WorkerScope.ForCompany`.
- `TaskOrchestrationConsumer` calls the engine with «Created» for every task it projects. Those tasks raise **no Task.Created event**, because only the manual form does; without this entry point a «when created» rule would miss every operation and request task. The event key is derived from (source event, task), because one source event can create two tasks.

**Actions reuse the existing write paths:**
- Status, priority, assignee and due date go through `TaskBulkService` (§10.13), so they produce the same events, holds, durations and notifications as the row menu.
- The notice goes through `TaskNotificationService.TaskAutomationNoticeAsync` (kind `task_automation`, one per rule and event).
- The rule acts as the system (actor 0), within its own company only.

**Safety:**
- `TaskAutomationRuns` has UNIQUE (RuleId, EventUid), so a redelivered event acts once.
- Loop guard: a rule acts on one task at most once per 10 minutes and at most 10 times in total. Beyond that it writes a `LoopGuard` row instead of acting.
- A rule whose conditions do not match writes no row, so the log shows only what rules did. Outcomes are Applied, Unchanged («already so»), Refused (with the reason) and LoopGuard.
- Deleting a rule is soft, so the log keeps naming it. Each company can have at most 100 rules.

**Kept apart from «قواعد التوليد التلقائي» (TM-7 TaskAutoRules):** those are fixed switches that create tasks from system state on a timer. These rules act on tasks that already exist. The two do not overlap.

**SQL:** `tasks_hub_slice_011.sql` adds the two new tables and touches no existing table. PARSEONLY is clean. A rolled-back dry run on CrossBuyDev gave 20 + 10 columns, 4 indexes and 8 CHECKs; a rule with no action and a duplicate run were both refused, and nothing was left behind. It is applied twice on CrossBuyDB2, Dev and Cert. **LIVE 2026-12-14** via TARGET on the owner's word, live history 2045 (6 named indexes, 8 CHECKs, 0 rows).

**Tests:** `TasksHubAutomationTests` (5):
- validation per field, with nothing saved;
- every action applied through the bulk path (Task.Assigned recorded, the notice delivered), and a non-matching task leaves no row;
- one event acts once, the loop guard holds inside the window, and the rule acts again after it;
- inactive, deleted and other-company rules never act;
- the consumer filters to Task.* events, and the derived key is stable and per task.

**Task.Escalated timeline arm (2026-12-14):** TARGET found 18 TimelineProjection rows for Task.Escalated dead on live at Attempts = 5 («no timeline presentation registered»). The escalation sweep has raised the type since Tasks & Calendar, but it was never listed in `TaskEvents`. Now `TaskEvents.Escalated` exists, with a strict arm in `TimelineEventPresenter` (title «صُعِّدت المهمة»). The test feeds it the real payload. Replaying the 18 Failed rows is a separate decision for the owner.

### 10.18 Workload grid (owner 2026-12-14 «موافق عليهم كلهم رتب وكمل»: the four remaining market gaps)

**Order agreed for the four:** (1) workload grid; (2) dependency arrows on the timeline; (3) task sharing with the customer in the portal; (4) mobile offline, which starts with a PROTOTYPE for the owner's approval before anything is built (standing rule).

**The screen** (Tasks → «ضغط العمل», Tasks.Manage, because other people's load is not public):
- One row per person, showing photo, online dot, open and overdue counts, load in working days with a bar, and day capacity with its source (roster, or the 480 default).
- Columns: overdue · the next 10 WORKING days (§10.14 calendar, today included when it is a working day) · later · no date.
- A cell shows the person's OPEN tasks due then and the estimated minutes left on them. Its shade deepens with load, and it turns red when the minutes due that day pass the person's daily capacity. A due date on a weekend or holiday lands on the next working day shown.
- Busiest person first. Search by name, team filter (select2), and pages.
- Clicking a cell lists its tasks (up to 100). Select some, pick a person, and the move runs through `/Tasks/BulkUpdate` (§10.13). Every task is authorised on its own row, refusals are listed with their reason under the field, and CB.confirmSave runs first. No write path of its own.

**Nothing is guessed:** a task's estimate is its own duration baseline (median − elapsed, never below 0, `TaskDurationStats`). A task with no baseline is counted «unestimated». Capacity is `TaskCapacityService` (§5b), reused as is.

**Code:** `TaskWorkloadService` (`Columns` and `Bucket` are pure and tested), `TasksController.Workload.cs` (`Workload`, `WorkloadCell` JSON), and `Views/Tasks/Workload.cshtml`. No SQL.

**Tests:** `TasksHubWorkloadTests` (3):
- weekend skipping, and a Friday due date landing on Sunday;
- open-only counting, Done and other companies excluded, unestimated counted, busiest first, cell list scoped to the company;
- the team filter and search.

### 10.19 Dependency arrows on the timeline (owner 2026-12-14 «موافق عليهم كلهم رتب وكمل», item 2)

**Before:** the timeline (§10.4) drew a hatched bar for a blocked task and named what it waited for in the tooltip. It drew no line from one task to the other, and it never showed a clash.

**What it does now:**
- Each predecessor → successor edge is drawn as an arrow when **both** bars are on the screen.
- The arrow leaves the predecessor from its finish side, or its start side for a start-bound kind (SS/SF). It enters the successor at its start, or its finish for FF/SF. In Arabic (RTL) the sides mirror.
- Arrows are navy. A **clash** is drawn as a red dashed arrow, and a red notice counts the clashes. A clash is a finish-bound edge (FS/FF) whose successor is due before its predecessor plus the lag. Start-bound kinds are never judged, because a bar starts on its creation day, not on a planned start.
- Hovering an arrow names both tasks.
- The arrows are an SVG layer redrawn on every vis render (pan, zoom, resize). A bar outside the visible window has no arrow until it scrolls in.
- Adding or removing an edge stays on the task screen (`DependencyAdd`/`DependencyRemove`, with the cycle check). The timeline remains read-only.

**Security:** `ITaskDependencyService.EdgesAmongAsync(co, ids)` returns only edges whose two ends are among the ids that the authorised read already returned (the same rows the list shows). An arrow can therefore never reveal a task the reader cannot see. It is company-scoped, an unresolved company reads nothing, and it is capped at 500 ids.

**Where:** `TaskDependencyEdge` (record and the pure `Clashes`) and `EdgesAmongAsync` in `BL/TasksCalendar/TaskDependencyService.cs`; one line in `TasksController.Timeline.cs`; the arrow layer in `Views/Tasks/Timeline.cshtml`. No SQL.

**Tests:** `TasksHubTimelineArrowTests` (2):
- both-ends-shown only, other company excluded, empty/unresolved input reads nothing;
- the clash rule for all four kinds, with lag and lead.

### 10.20 Sharing a task with the customer (owner 2026-12-14 «موافق عليهم كلهم رتب وكمل», item 3)

**Before:** a customer who asked for work from the portal (§10.15) saw their request's status line and nothing else. They got no word from the team doing the work and had no way to answer a question about it.

**What it does now:**
- **Staff side.** On the task screen, a task raised by a portal request shows a card «المحادثة مع العميل». It shows the customer's name and the request subject, the messages as chat bubbles (customer vs team, team members with their photos), and a box «إرسال للعميل».
- **Every message asks first.** CB.confirmSave names the customer and shows the exact text they will read. Errors appear in red under the box.
- **Customer side.** The customer sees the conversation in the portal's existing «المستجدات» (Updates) list as «طلبك رقم N». They read it and reply on the existing portal conversation screen.
- **Replies come back.** A customer reply appears on the task card, marked as the customer's.
- **The card stays hidden** for a task that did not come from the portal.

**No second store.** The conversation is a Communication-platform thread, the same tables as the task's own comments. It is anchored on the **request** (`TaskRequest`), not the task:
- The task's own thread stays the team's internal discussion, and the customer can never reach it.
- The request thread is opened at the **Public** ceiling. Every message written from the card is Public.
- The card lists only Public comments, so it shows exactly what the customer reads. An internal note written into the same thread through the generic API is hidden from both.

**Security (the five external conditions, unchanged and re-proven on every call by `CommPortalService`):**
- `CommExternalAccessPolicy` gains a `TaskRequest` arm. The customer comes from the request **row**: same company, `Channel = Portal`, `CustomerId = portal.CustomerId`. An internal request never resolves to a customer.
- The only portal user added to the thread is the requester (`TaskRequests.PortalUserId`). A colleague at the same customer is not a participant.
- `CommunicationPlatformOptions` registers `TaskRequest` in both halves of the code-only external registration: the privacy policy (Public ceiling) and the backend reference `CommExternalAccessPolicy.TaskRequest`. A configured reference that does not match is refused.
- `EntityRegistry.TaskRequest.SupportsComments = true`.
- **`CommPortalService` list read is now per anchor type.** Its own ownership read (`OwnedAnchorIdsAsync` → `OwnedAnchorsAsync`) matched quotation ids only and ignored the type. With a second anchor type, a request id equal to one of the customer's quotation ids would have passed. Each type now has its arm, mirroring the policy. My round-trip test found this: the list came back empty.
- **`TasksAccessService` answers a request as its task.** A permission question about `(TaskRequest, id)` is resolved to the request's task (company-checked) and follows the task's row rule. Before this change, anyone holding the module-level Tasks answer could open any request's conversation by id.
- Reading the card requires task Read. Writing to the customer requires task Edit, because the writer speaks for the company. Both are checked in the action bodies (`TasksController.CustomerConversation.cs`).

**Where:**
- `BL/TasksHub/TaskCustomerConversationService.cs` (`ForTaskAsync` never creates a thread; `PostAsync` opens the thread, adds the requester and writes one Public comment).
- `TasksController.CustomerConversation.cs` (`CustomerConversation` GET, `CustomerMessage` POST).
- The card in `Views/Tasks/Detail.cshtml`.
- One label in `Views/ClientPortal/Updates.cshtml`.
- No SQL: the Comm tables already exist.

**Tests:**
- `TasksHubCustomerConversationTests` (7):
  - the control round trip (team → customer reads → customer replies → team sees it);
  - another customer, another company and a non-participant colleague see nothing;
  - a participant row alone never opens another customer's request;
  - an internal request has no conversation;
  - an internal note never leaks;
  - empty and overlong messages are refused before any write;
  - the production defaults, with a forged reference refused.
- `TasksHubRequestAccessTests` (1): a request is answered as its task.

### 10.21 Tasks on the phone with no connection (built 2026-12-14)

The owner approved the prototype pages `tasks-offline`, `task-offline` and `tasks-sync` (design-output/executive-prototype) on 2026-12-14 with «yes». The mobile app now keeps working when the network drops, and sends what was done when it returns.

**What works offline:** completing a task or starting work, a comment, the timer, a sub-task (it goes to the parent task's assignee), and a new task for oneself (once, not repeating). **What needs the connection:** assigning to someone else, claiming from the team queue, handing over, pausing, following, and big attachments. Those buttons say so instead of failing.

**On the phone** (`crossbuy_mobile/lib/services/tasks_offline.dart`):
- Every read keeps its copy: the lists, each opened task and its comments, the summary. The time stored with each copy is the server's own (its `Date` header). My open tasks are kept readable in advance: up to 20 per pass, refreshed after 15 minutes.
- Each signed-in person has their own queue, keyed by the token's `employeeId`. One person's actions are never sent with another person's token.
- Every action gets its own id (a v4 UUID). Actions are sent in the order they happened: by hand with «أرسل الآن», and on their own every 20 seconds while something waits.
- The offline timer runs on the phone's clock and is sent as one period with its real start and end. A period under one minute is dropped.

**On the server** (`POST /api/tasks/sync`, `BL/TasksHub/TaskOfflineSyncService.cs`):
- **Done once.** A receipt row (`TaskSyncReceipts`, slice 012) is written first, in the same transaction as the action. The unique index (CompanyId, EmployeeId, ClientActionId) refuses a second copy. If an action is sent twice, for example because its answer was lost on the way back, the second copy is answered `duplicate` and nothing runs. A refused action is remembered as Failed, so a resend gets the same answer.
- **The real time.** A task completed at 09:12 on the phone records `CompletedAt` = 09:12, and a first start records `StartedAt`. The phone's clock is a claim, so the time is bounded: never in the future, never before the phone last read the task, and never more than 7 days old (`Bound`).
- **Nothing is overwritten without asking.** Suppose someone else changes the task after the phone's last read: reassigns, completes, reopens, cancels, changes the due date, approves a pause, or changes the stage. The action is then not run. It comes back as a `conflict` naming who, what and when. It runs only when the person sends it again with `Force`, through «أضِف … كما هي الآن». The check reads the business events, so it covers every place a task can change. The clock's own events (overdue, escalated) are not conflicts, and neither are the person's own changes.
- **No second set of rules.** Every action asks `ITasksAccessService` the web's question: Complete, Edit, or Edit plus Create. The work is done by the web's services: TaskService, TaskRelationsService, TimesheetService (new `AddTimedAsync` and `StopAtAsync`) and the communication platform's comments. Being offline is not a way around a permission or a company.
- At most 50 actions per batch.

**SQL:** `deploy/sql/tasks_hub_slice_012.sql`, sha256 `78d777e2cd809831935d0034e89bc3d3357b27d304e427b5f730fb9f77c10c6f` (v2, after TARGET's review).
- **One transaction that checks itself.** The unique index IS the done-once guarantee, so the table never exists without it. Table, CreatedAt default, Outcome CHECK and index are made under XACT_ABORT in one transaction. The script then reads them back and refuses (THROW 51012, nothing committed) if any is missing, not unique, untrusted or disabled.
- **No foreign keys, by design.** A receipt is an append-only record of what a phone sent. It must outlive the task it names, because tasks can be deleted, and a lost receipt would let a late resend run twice. CompanyId and EmployeeId come from the signed-in context, never from the request.
- Checked: PARSEONLY passed. Rolled-back dry runs on CrossBuyDev covered a fresh create, a second run (no change), a v1 table without the default (the default is added) and a disabled index (refused, nothing left). The v1 checks also passed: duplicate 2601, invalid Outcome 547.
- Applied to local CrossBuyDB2 on DESKTOP-K8SA5SV. Live waits for TARGET and the owner's word.

**Tests:** `TasksHubOfflineSyncTests` (8):
- a completion keeps its real time, and a second copy is done once (one `Task.Completed` event);
- a comment sent twice is added once;
- someone else's reassignment is a conflict that writes nothing, until Force;
- my own changes are not a conflict;
- the phone's clock is bounded;
- an offline timer logs its real period, and an overlapping one is refused and remembered;
- a refused permission and another company both write nothing, beside a control that succeeds;
- an offline-created task is the creator's own, a sub-task lands under its parent, and an empty title is refused.
