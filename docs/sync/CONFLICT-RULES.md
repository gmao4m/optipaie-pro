# Conflict rules — entity by entity (1.68.0)

The code that applies these rules is `src/OptiPaie.Data/Sync/OfficeApply.cs` (the office) and `src/OptiPaie.Data/Sync/MemberApply.cs`
(an online PC). Money is listed in `MoneyRules` (`src/OptiPaie.Data/Sync/SyncRules.cs`); the natural keys are read from the
database's own UNIQUE rules (`TableShape.NaturalOf`, `src/OptiPaie.Data/Sync/SyncModel.cs`), so this table and the code cannot
drift apart: the table below was generated from the same schema (migrations 0001–0055).

## The rules, in the order the office applies them

1. **Exactly once.** Every save carries its own number (`SaveId`, a GUID made by the sender) and the server's order number
   (`ServerSeq`). The office writes the number in `SyncApplied` in the same transaction as the data. A save seen again is
   answered again and changes nothing (P4).
2. **Order comes from the server.** Saves are applied in `ServerSeq` order; one PC's saves in its own `DeviceSeq` order. A PC
   clock is only recorded (`ClockOffset`), never used to order (P12).
3. **A save whose parent has not arrived waits.** An advance waits for its employee, a payslip line for its payslip. It never
   fails and is never dropped (`Waiting` count on the sync screen).
4. **Field by field.** A save carries only the fields it changed (`Fields`) and what the sender saw before (`Base`).
   - **Different fields of one record → both kept** (P7).
   - **Same field, the value here is still what he saw → his value is written.** Nobody else touched it.
   - **Same field changed on both sides, no money → the later save in server order wins.** The other value goes to
     `SyncHistory` with both authors, visible on the sync screen (P8).
   - **Same field changed on both sides, money → nothing is written.** A decision waits on the owner's screen with both
     values, both authors and both times (`SyncDecisions`). It never times out (P9).
5. **Natural keys.** Two new records with the same natural key (below) are the same thing: they meet as one record and the
   field rules above apply. Never two rows, never a silent overwrite. A field he left **empty** on his new record is not a
   change he made: the office's value stays and comes back to his PC (test
   `The_same_day_of_the_same_employee_typed_on_two_PCs_offline_is_one_record`).
6. **Stale base = conflict.** If what he saw (`Base`) is no longer what is here, rule 4 decides, never a blind write.
7. **Deletes.**
   - A delete is an explicit, authored change carrying the whole record. It is applied as a delete and the record goes to the
     30-day bin (`SyncBin`), restorable from the « Corbeille » tab.
   - Records the program deletes by a flag (`IsDeleted`) travel as that flag and can be put back the usual way.
   - **A delete against somebody's edit, in either order → a decision for the owner** (P10).
   - **A missing row is never a delete.** No code path removes a row because the other side lacks it (P11).
8. **Rights.** A save touching a table the sender's role may not write is refused, in words, and his copy is put back
   (`RoleRules`). A field his role does not see (salary for a role without salary) is never compared and never written.
9. **Month lease.** A save that writes a month's payroll (`PayrollRuns`, `Payslips`, `PayrollDetails`, `PayslipLeaveDays`)
   from a PC that does not hold that month's lease is refused, in words, naming who holds it (P17).

## Table by table

`*` after a natural key = a partial rule (only rows not deleted, or only active ones).

| Table | Identity | Natural key | Money fields | Delete | Same-field rule |
|---|---|---|---|---|---|
| `AppSettings` | SettingKey | none (the number is the identity) | — | authored delete → 30-day bin | later save wins (history kept); settings of one PC (language, theme, account…) never travel |
| `ArchiveDocuments` | Id | none (the number is the identity) | — | authored delete → 30-day bin | later save wins (history kept) |
| `AssetAssignments` | Id | (AssetId, EmployeeId) * | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Assets` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `AttendanceRecords` | Id | (EmployeeId, WorkDate) * | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `AuditLog` | Id | none (the number is the identity) | — | authored delete → 30-day bin | later save wins (history kept) |
| `BackupRecords` | Id | none (the number is the identity) | — | authored delete → 30-day bin | never travels (this PC only) |
| `BehaviorLogs` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `CandidateAttachments` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Candidates` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Companies` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `CompanyWorkCalendar` | CompanyId | none (the number is the identity) | RestDayRate | authored delete → 30-day bin | other fields: later save wins (history kept); money fields: **owner decides** |
| `Departments` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `EmployeeBin` | Id | none (the number is the identity) | — | authored delete → 30-day bin | never travels (this PC only) |
| `EmployeeContractKinds` | Id | none (the number is the identity) | — | authored delete → 30-day bin | later save wins (history kept) |
| `EmployeeElements` | Id | (EmployeeId, ElementId) | every field | authored delete → 30-day bin | **owner decides** on any same-field clash |
| `Employees` | Id | none (the number is the identity) | BaseSalary | flag `IsDeleted` (restorable) | other fields: later save wins (history kept); money fields: **owner decides** |
| `EmploymentContracts` | Id | none (the number is the identity) | BaseSalary | flag `IsDeleted` (restorable) | other fields: later save wins (history kept); money fields: **owner decides** |
| `EvalCriteria` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `EvalPeriods` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `EvalTemplates` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `EvaluationScores` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Evaluations` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Holidays` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Interviews` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `JobPostings` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `Languages` | Code | none (the number is the identity) | — | authored delete → 30-day bin | never travels (this PC only) |
| `LeaveOpeningBalances` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `LeaveRequests` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `LeaveTypes` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `LegalParameters` | Id | (ParamKey, EffectiveFrom) | every field | authored delete → 30-day bin | **owner decides** on any same-field clash |
| `LicenseModules` | ModuleKey | none (the number is the identity) | — | authored delete → 30-day bin | never travels (this PC only) |
| `LicenseState` | Id | none (the number is the identity) | — | authored delete → 30-day bin | never travels (this PC only) |
| `LoanMovements` | Id | none (the number is the identity) | every field | authored delete → 30-day bin | **owner decides** on any same-field clash |
| `LoanRepayments` | Id | (LoanId, Year, Month) * | every field | flag `IsDeleted` (restorable) | **owner decides** on any same-field clash |
| `Loans` | Id | none (the number is the identity) | every field | flag `IsDeleted` (restorable) | **owner decides** on any same-field clash |
| `PayPeriodRules` | Id | (CompanyId, FromYear, FromMonth) | — | authored delete → 30-day bin | later save wins (history kept) |
| `PayrollDetails` | Id | none (the number is the identity) | every field | authored delete → 30-day bin | **owner decides** on any same-field clash; needs the month lease |
| `PayrollElements` | Id | none (the number is the identity) | every field | flag `IsDeleted` (restorable) | **owner decides** on any same-field clash |
| `PayrollRuns` | Id | (CompanyId, PeriodYear, PeriodMonth) | every field | authored delete → 30-day bin | **owner decides** on any same-field clash; needs the month lease |
| `PayslipLeaveDays` | Id | none (the number is the identity) | every field | authored delete → 30-day bin | **owner decides** on any same-field clash; needs the month lease |
| `Payslips` | Id | (RunId, EmployeeId) * | every field | authored delete → 30-day bin | **owner decides** on any same-field clash; needs the month lease |
| `TimeClockDays` | EmployeeId, WorkDate | none (the number is the identity) | — | authored delete → 30-day bin | later save wins (history kept) |
| `TimeClockDevices` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `TimeClockLinks` | Id | (CompanyId, SourceKey, UserNumber) | — | authored delete → 30-day bin | later save wins (history kept) |
| `TimeClockPunches` | Id | (CompanyId, SourceKey, UserNumber, PunchTime) | — | authored delete → 30-day bin | later save wins (history kept) |
| `TrainingParticipants` | Id | (SessionId, EmployeeId) * | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `TrainingSessions` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |
| `TrialState` | Id | none (the number is the identity) | — | authored delete → 30-day bin | never travels (this PC only) |
| `Users` | Id | (Username) * | — | flag `IsDeleted` (restorable) | later save wins (history kept); changed only online (Class C) |
| `WorkCertificates` | Id | none (the number is the identity) | — | flag `IsDeleted` (restorable) | later save wins (history kept) |

## What the owner sees for a decision

The « Décisions » tab of « Synchronisation » shows, for each waiting decision: the record, the field, **his value with his name
and time**, **the office's value with its author and time**, and two buttons: « Prendre la sienne » / « Garder celle du bureau ».
Nothing is overwritten until he presses one. The choice is written in the history and travels back to the online PC.

**What waits with it (1.69.0).** Only the online user's later saves that write the same record, or point to a record the
disputed save created, wait behind the decision (« touche la même fiche qu'une saisie qui attend la décision de
l'administrateur »), and they pass in his order right after the choice. Everything else of his — attendance, leave, other
employees, other advances — is applied at once. Until 1.68.0 one disputed save held every later save of that user until the
decision; the two-process run of T3 found it. Test: `A_decision_holds_only_its_own_record_and_his_other_work_goes_on`.
