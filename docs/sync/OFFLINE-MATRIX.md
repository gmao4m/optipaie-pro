# Offline matrix — what an online user may do without a connection (1.68.0)

Generated from the code (every public method of `src/OptiPaie.Services` whose name changes data), then classified. The rule of the brief applies: **anything not clearly B or C is A.**

| Class | Meaning | How it is enforced |
|---|---|---|
| **A** | Free offline: create, modify, delete. No limit of number, days or licence state. | The save writes the data and its change-log line in ONE transaction (`ChangeLog.Record` through `IChangeLogGate`, `src/OptiPaie.Data/Context/UnitOfWork.cs`). Nothing asks the server. |
| **B** | Offline **with the month lease**: running, closing, correcting or deleting the payslips of a month. | `MonthLeases.Check` (`src/OptiPaie.Services/Online/Sync/MonthLeases.cs`) before the payroll computes (`BatchPayrollService.MonthCheck`) and again on every save touching a month (`MemberSync.Record` → `SyncMonths.Of`); the office refuses a save for a month it did not hand over (`MonthLeases.Refusal`). The office holds every month by default. |
| **C** | Online only: user accounts (a member's save touching `Users` while offline is refused, `MemberSync.Record`), online users, seats, keys, licence, the customer account. | These call the server by nature; refused with a sentence that says what to do (`Online_Busy_UsersOnline`, `Sync_NeedsLine`), never an error code. |
| PC | Local to this PC, never travels. | Tables in `ReplicaChanges.LocalTables`, settings in `ReplicaChanges.IsLocalSetting`. |

Reading, printing and exporting (payslips, reports, PDF, Excel) write nothing and work offline on the PC's own copy.

**Totals (checked 2026-12-22, one row per method, overloads counted separately):**

| Class | Rows |
|---|---:|
| A — free offline | 139 |
| B — with the month lease | 8 |
| C — online only | 33 |
| This PC only | 11 |
| Writes nothing | 6 |
| **Total** | **197** |

139 + 8 + 33 + 11 + 6 = 197. The 1.68.0 report printed only the first three (180) — the 17 others are the « This PC only » (11) and « Writes nothing » (6) sections below. 189 distinct names: 8 methods have overloads (`BatchPayrollService.Run`, `ContractService.Terminate`, `EmployeeService.Delete`, `LeaveService.SaveSettings`, `LoanService.ApplyPayrollRepayment`, `LoanService.RecordPayrollDeductions` ×3, `PayrollService.Generate`), each listed on its own line.

**Role rights still apply offline.** A member writes only the tables his role may write (`TableRights.Allows`). A tampered program that writes anyway is refused by the office, in words (`OfficeApply`, reason `permission`), and his copy is put back.

## Class A — free offline (139)

| Operation | File |
|---|---|
| `AssetService.Save` | [AssetService.cs:38](../../src/OptiPaie.Services/AssetService.cs#L38) |
| `AssetService.Assign` | [AssetService.cs:90](../../src/OptiPaie.Services/AssetService.cs#L90) |
| `AssetService.Return` | [AssetService.cs:166](../../src/OptiPaie.Services/AssetService.cs#L166) |
| `AssetService.ReturnFrom` | [AssetService.cs:193](../../src/OptiPaie.Services/AssetService.cs#L193) |
| `AssetService.SetStatus` | [AssetService.cs:253](../../src/OptiPaie.Services/AssetService.cs#L253) |
| `AssetService.Delete` | [AssetService.cs:275](../../src/OptiPaie.Services/AssetService.cs#L275) |
| `AtsDrtDocumentService.GenerateAts` | [AtsDrtDocumentService.cs:126](../../src/OptiPaie.Services/AtsDrtDocumentService.cs#L126) |
| `AtsDrtDocumentService.GenerateDrt` | [AtsDrtDocumentService.cs:137](../../src/OptiPaie.Services/AtsDrtDocumentService.cs#L137) |
| `AtsDrtDocumentService.GenerateCalibrationSheet` | [AtsDrtDocumentService.cs:148](../../src/OptiPaie.Services/AtsDrtDocumentService.cs#L148) |
| `AtsService.SavePosting` | [AtsService.cs:45](../../src/OptiPaie.Services/AtsService.cs#L45) |
| `AtsService.SetPostingStatus` | [AtsService.cs:95](../../src/OptiPaie.Services/AtsService.cs#L95) |
| `AtsService.DeletePosting` | [AtsService.cs:112](../../src/OptiPaie.Services/AtsService.cs#L112) |
| `AtsService.SaveCandidate` | [AtsService.cs:159](../../src/OptiPaie.Services/AtsService.cs#L159) |
| `AtsService.MoveStage` | [AtsService.cs:220](../../src/OptiPaie.Services/AtsService.cs#L220) |
| `AtsService.MoveNext` | [AtsService.cs:271](../../src/OptiPaie.Services/AtsService.cs#L271) |
| `AtsService.MoveBack` | [AtsService.cs:280](../../src/OptiPaie.Services/AtsService.cs#L280) |
| `AtsService.Reject` | [AtsService.cs:288](../../src/OptiPaie.Services/AtsService.cs#L288) |
| `AtsService.Hire` | [AtsService.cs:329](../../src/OptiPaie.Services/AtsService.cs#L329) |
| `AtsService.DeleteCandidate` | [AtsService.cs:425](../../src/OptiPaie.Services/AtsService.cs#L425) |
| `AtsService.SaveInterview` | [AtsService.cs:474](../../src/OptiPaie.Services/AtsService.cs#L474) |
| `AtsService.DeleteInterview` | [AtsService.cs:502](../../src/OptiPaie.Services/AtsService.cs#L502) |
| `AtsService.AddAttachment` | [AtsService.cs:514](../../src/OptiPaie.Services/AtsService.cs#L514) |
| `AtsService.DeleteAttachment` | [AtsService.cs:542](../../src/OptiPaie.Services/AtsService.cs#L542) |
| `AttendanceService.Save` | [AttendanceService.cs:44](../../src/OptiPaie.Services/AttendanceService.cs#L44) |
| `AttendanceService.SaveMany` | [AttendanceService.cs:82](../../src/OptiPaie.Services/AttendanceService.cs#L82) |
| `AttendanceService.SetDayHours` | [AttendanceService.cs:125](../../src/OptiPaie.Services/AttendanceService.cs#L125) |
| `AttendanceService.SetDayStatus` | [AttendanceService.cs:242](../../src/OptiPaie.Services/AttendanceService.cs#L242) |
| `AttendanceService.SetDayStatusBulk` | [AttendanceService.cs:248](../../src/OptiPaie.Services/AttendanceService.cs#L248) |
| `AttendanceService.Delete` | [AttendanceService.cs:311](../../src/OptiPaie.Services/AttendanceService.cs#L311) |
| `AttendanceService.ClearDay` | [AttendanceService.cs:327](../../src/OptiPaie.Services/AttendanceService.cs#L327) |
| `AttendanceService.ClearDayBulk` | [AttendanceService.cs:354](../../src/OptiPaie.Services/AttendanceService.cs#L354) |
| `AttendanceService.SaveSettings` | [AttendanceService.cs:477](../../src/OptiPaie.Services/AttendanceService.cs#L477) |
| `AuditService.Record` | [AuditService.cs:74](../../src/OptiPaie.Services/AuditService.cs#L74) |
| `CnasDeclarationService.ValidateDasForExport` | [CnasDeclarationService.cs:369](../../src/OptiPaie.Services/CnasDeclarationService.cs#L369) |
| `CompanyService.Create` | [CompanyService.cs:28](../../src/OptiPaie.Services/CompanyService.cs#L28) |
| `CompanyService.CreateFromName` | [CompanyService.cs:40](../../src/OptiPaie.Services/CompanyService.cs#L40) |
| `CompanyService.Update` | [CompanyService.cs:68](../../src/OptiPaie.Services/CompanyService.cs#L68) |
| `CompanyService.Delete` | [CompanyService.cs:96](../../src/OptiPaie.Services/CompanyService.cs#L96) |
| `ContractService.Save` | [ContractService.cs:47](../../src/OptiPaie.Services/ContractService.cs#L47) |
| `ContractService.CreateDraftFromEmployee` | [ContractService.cs:109](../../src/OptiPaie.Services/ContractService.cs#L109) |
| `ContractService.CreateFromEmployee` | [ContractService.cs:153](../../src/OptiPaie.Services/ContractService.cs#L153) |
| `ContractService.Activate` | [ContractService.cs:171](../../src/OptiPaie.Services/ContractService.cs#L171) |
| `ContractService.Terminate` | [ContractService.cs:216](../../src/OptiPaie.Services/ContractService.cs#L216) |
| `ContractService.Terminate` | [ContractService.cs:221](../../src/OptiPaie.Services/ContractService.cs#L221) |
| `ContractService.Renew` | [ContractService.cs:288](../../src/OptiPaie.Services/ContractService.cs#L288) |
| `ContractService.Delete` | [ContractService.cs:360](../../src/OptiPaie.Services/ContractService.cs#L360) |
| `DepartmentService.Save` | [DepartmentService.cs:70](../../src/OptiPaie.Services/DepartmentService.cs#L70) |
| `DepartmentService.Remove` | [DepartmentService.cs:126](../../src/OptiPaie.Services/DepartmentService.cs#L126) |
| `EmployeeService.Create` | [EmployeeService.cs:41](../../src/OptiPaie.Services/EmployeeService.cs#L41) |
| `EmployeeService.Update` | [EmployeeService.cs:51](../../src/OptiPaie.Services/EmployeeService.cs#L51) |
| `EmployeeService.SetContractKind` | [EmployeeService.cs:135](../../src/OptiPaie.Services/EmployeeService.cs#L135) |
| `EmployeeService.SetWorkWeek` | [EmployeeService.cs:193](../../src/OptiPaie.Services/EmployeeService.cs#L193) |
| `EmployeeService.Delete` | [EmployeeService.cs:272](../../src/OptiPaie.Services/EmployeeService.cs#L272) |
| `EmployeeService.Delete` | [EmployeeService.cs:279](../../src/OptiPaie.Services/EmployeeService.cs#L279) |
| `EmployeeService.PurgeBin` | [EmployeeService.cs:316](../../src/OptiPaie.Services/EmployeeService.cs#L316) |
| `EmployeeService.DeleteFromBin` | [EmployeeService.cs:321](../../src/OptiPaie.Services/EmployeeService.cs#L321) |
| `EmployeeService.RestoreFromBin` | [EmployeeService.cs:328](../../src/OptiPaie.Services/EmployeeService.cs#L328) |
| `EmployeeService.AssignElement` | [EmployeeService.cs:391](../../src/OptiPaie.Services/EmployeeService.cs#L391) |
| `EmployeeService.UpdateElement` | [EmployeeService.cs:420](../../src/OptiPaie.Services/EmployeeService.cs#L420) |
| `EmployeeService.RemoveElement` | [EmployeeService.cs:440](../../src/OptiPaie.Services/EmployeeService.cs#L440) |
| `HolidayService.Add` | [HolidayService.cs:34](../../src/OptiPaie.Services/HolidayService.cs#L34) |
| `HolidayService.Delete` | [HolidayService.cs:44](../../src/OptiPaie.Services/HolidayService.cs#L44) |
| `EmployeeImportExportService.WriteTemplate` | [EmployeeImportExportService.cs:55](../../src/OptiPaie.Services/ImportExport/EmployeeImportExportService.cs#L55) |
| `LeaveService.Save` | [LeaveService.cs:78](../../src/OptiPaie.Services/LeaveService.cs#L78) |
| `LeaveService.Submit` | [LeaveService.cs:158](../../src/OptiPaie.Services/LeaveService.cs#L158) |
| `LeaveService.ReturnToDraft` | [LeaveService.cs:187](../../src/OptiPaie.Services/LeaveService.cs#L187) |
| `LeaveService.Approve` | [LeaveService.cs:206](../../src/OptiPaie.Services/LeaveService.cs#L206) |
| `LeaveService.Reject` | [LeaveService.cs:248](../../src/OptiPaie.Services/LeaveService.cs#L248) |
| `LeaveService.Cancel` | [LeaveService.cs:269](../../src/OptiPaie.Services/LeaveService.cs#L269) |
| `LeaveService.Delete` | [LeaveService.cs:303](../../src/OptiPaie.Services/LeaveService.cs#L303) |
| `LeaveService.SaveOpeningBalances` | [LeaveService.cs:474](../../src/OptiPaie.Services/LeaveService.cs#L474) |
| `LeaveService.ComputeFinalSettlement` | [LeaveService.cs:590](../../src/OptiPaie.Services/LeaveService.cs#L590) |
| `LeaveService.SaveSettings` | [LeaveService.cs:655](../../src/OptiPaie.Services/LeaveService.cs#L655) |
| `LeaveService.SaveSettings` | [LeaveService.cs:657](../../src/OptiPaie.Services/LeaveService.cs#L657) |
| `LeaveTypeService.Save` | [LeaveTypeService.cs:37](../../src/OptiPaie.Services/LeaveTypeService.cs#L37) |
| `LeaveTypeService.SetActive` | [LeaveTypeService.cs:57](../../src/OptiPaie.Services/LeaveTypeService.cs#L57) |
| `LoanService.Save` | [LoanService.cs:49](../../src/OptiPaie.Services/LoanService.cs#L49) |
| `LoanService.SetStatus` | [LoanService.cs:205](../../src/OptiPaie.Services/LoanService.cs#L205) |
| `LoanService.Delete` | [LoanService.cs:269](../../src/OptiPaie.Services/LoanService.cs#L269) |
| `LoanService.Movements` | [LoanService.cs:402](../../src/OptiPaie.Services/LoanService.cs#L402) |
| `LoanService.Repayments` | [LoanService.cs:403](../../src/OptiPaie.Services/LoanService.cs#L403) |
| `LoanService.Issued` | [LoanService.cs:404](../../src/OptiPaie.Services/LoanService.cs#L404) |
| `LoanService.AddManualRepayment` | [LoanService.cs:845](../../src/OptiPaie.Services/LoanService.cs#L845) |
| `LoanService.SetDeferral` | [LoanService.cs:921](../../src/OptiPaie.Services/LoanService.cs#L921) |
| `LoanService.RemoveRepayment` | [LoanService.cs:988](../../src/OptiPaie.Services/LoanService.cs#L988) |
| `LoanService.RecordPayrollDeductions` | [LoanService.cs:1151](../../src/OptiPaie.Services/LoanService.cs#L1151) |
| `LoanService.RecordPayrollDeductions` | [LoanService.cs:1159](../../src/OptiPaie.Services/LoanService.cs#L1159) |
| `LoanService.RecordPayrollDeductions` | [LoanService.cs:1165](../../src/OptiPaie.Services/LoanService.cs#L1165) |
| `LoanService.RecordPayrollDeductionsByKind` | [LoanService.cs:1176](../../src/OptiPaie.Services/LoanService.cs#L1176) |
| `LoanService.RecordForPayslip` | [LoanService.cs:1201](../../src/OptiPaie.Services/LoanService.cs#L1201) |
| `LoanService.ApplyPayrollRepaymentByKind` | [LoanService.cs:1208](../../src/OptiPaie.Services/LoanService.cs#L1208) |
| `LoanService.ApplyPayrollRepayment` | [LoanService.cs:1220](../../src/OptiPaie.Services/LoanService.cs#L1220) |
| `LoanService.ApplyPayrollRepayment` | [LoanService.cs:1227](../../src/OptiPaie.Services/LoanService.cs#L1227) |
| `LoanService.SaveRecoveryFloor` | [LoanService.cs:1700](../../src/OptiPaie.Services/LoanService.cs#L1700) |
| `LoanService.SettleForExit` | [LoanService.cs:1738](../../src/OptiPaie.Services/LoanService.cs#L1738) |
| `PayPeriodService.Save` | [PayPeriodService.cs:79](../../src/OptiPaie.Services/PayPeriodService.cs#L79) |
| `PayrollElementService.Create` | [PayrollElementService.cs:30](../../src/OptiPaie.Services/PayrollElementService.cs#L30) |
| `PayrollElementService.Update` | [PayrollElementService.cs:46](../../src/OptiPaie.Services/PayrollElementService.cs#L46) |
| `PayrollElementService.Delete` | [PayrollElementService.cs:74](../../src/OptiPaie.Services/PayrollElementService.cs#L74) |
| `PerformanceService.SaveTemplate` | [PerformanceService.cs:114](../../src/OptiPaie.Services/PerformanceService.cs#L114) |
| `PerformanceService.DuplicateTemplate` | [PerformanceService.cs:177](../../src/OptiPaie.Services/PerformanceService.cs#L177) |
| `PerformanceService.SetDefaultTemplate` | [PerformanceService.cs:222](../../src/OptiPaie.Services/PerformanceService.cs#L222) |
| `PerformanceService.DeleteTemplate` | [PerformanceService.cs:245](../../src/OptiPaie.Services/PerformanceService.cs#L245) |
| `PerformanceService.SavePeriod` | [PerformanceService.cs:292](../../src/OptiPaie.Services/PerformanceService.cs#L292) |
| `PerformanceService.ClosePeriod` | [PerformanceService.cs:313](../../src/OptiPaie.Services/PerformanceService.cs#L313) |
| `PerformanceService.ReopenPeriod` | [PerformanceService.cs:315](../../src/OptiPaie.Services/PerformanceService.cs#L315) |
| `PerformanceService.DeletePeriod` | [PerformanceService.cs:330](../../src/OptiPaie.Services/PerformanceService.cs#L330) |
| `PerformanceService.CreateEvaluation` | [PerformanceService.cs:407](../../src/OptiPaie.Services/PerformanceService.cs#L407) |
| `PerformanceService.SaveEvaluation` | [PerformanceService.cs:470](../../src/OptiPaie.Services/PerformanceService.cs#L470) |
| `PerformanceService.CompleteEvaluation` | [PerformanceService.cs:507](../../src/OptiPaie.Services/PerformanceService.cs#L507) |
| `PerformanceService.ReopenEvaluation` | [PerformanceService.cs:533](../../src/OptiPaie.Services/PerformanceService.cs#L533) |
| `PerformanceService.DeleteEvaluation` | [PerformanceService.cs:548](../../src/OptiPaie.Services/PerformanceService.cs#L548) |
| `PerformanceService.ComputeLineScore` | [PerformanceService.cs:574](../../src/OptiPaie.Services/PerformanceService.cs#L574) |
| `PerformanceService.ComputeTotal` | [PerformanceService.cs:605](../../src/OptiPaie.Services/PerformanceService.cs#L605) |
| `PerformanceService.DeleteBehavior` | [PerformanceService.cs:675](../../src/OptiPaie.Services/PerformanceService.cs#L675) |
| `SettingsService.SetLanguage` | [SettingsService.cs:28](../../src/OptiPaie.Services/SettingsService.cs#L28) |
| `SettingsService.SetTheme` | [SettingsService.cs:38](../../src/OptiPaie.Services/SettingsService.cs#L38) |
| `SettingsService.SetDefaultCompanyId` | [SettingsService.cs:56](../../src/OptiPaie.Services/SettingsService.cs#L56) |
| `SettingsService.Set` | [SettingsService.cs:84](../../src/OptiPaie.Services/SettingsService.cs#L84) |
| `StandingPayService.Assign` | [StandingPayService.cs:119](../../src/OptiPaie.Services/StandingPayService.cs#L119) |
| `StandingPayService.SetProration` | [StandingPayService.cs:223](../../src/OptiPaie.Services/StandingPayService.cs#L223) |
| `TimeClockService.LinkDevice` | [TimeClockService.cs:143](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L143) |
| `TimeClockService.RemoveDevice` | [TimeClockService.cs:167](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L167) |
| `TimeClockService.SetDeviceClock` | [TimeClockService.cs:197](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L197) |
| `TimeClockService.SetDeviceClockReported` | [TimeClockService.cs:504](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L504) |
| `TimeClockService.ApplyFileMapping` | [TimeClockService.cs:614](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L614) |
| `TimeClockService.Confirm` | [TimeClockService.cs:728](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L728) |
| `TimeClockService.Reject` | [TimeClockService.cs:772](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L772) |
| `TimeClockService.SaveSetup` | [TimeClockService.cs:851](../../src/OptiPaie.Services/TimeClock/TimeClockService.cs#L851) |
| `TrainingService.Save` | [TrainingService.cs:34](../../src/OptiPaie.Services/TrainingService.cs#L34) |
| `TrainingService.SetStatus` | [TrainingService.cs:89](../../src/OptiPaie.Services/TrainingService.cs#L89) |
| `TrainingService.Delete` | [TrainingService.cs:106](../../src/OptiPaie.Services/TrainingService.cs#L106) |
| `TrainingService.SetResult` | [TrainingService.cs:188](../../src/OptiPaie.Services/TrainingService.cs#L188) |
| `TrainingService.SetExpiry` | [TrainingService.cs:207](../../src/OptiPaie.Services/TrainingService.cs#L207) |
| `TrainingService.RemoveParticipant` | [TrainingService.cs:289](../../src/OptiPaie.Services/TrainingService.cs#L289) |
| `WithoutContractRules.Set` | [WithoutContractRules.cs:105](../../src/OptiPaie.Services/WithoutContractRules.cs#L105) |
| `WorkCalendarService.SaveSettings` | [WorkCalendarService.cs:46](../../src/OptiPaie.Services/WorkCalendarService.cs#L46) |
| `WorkCertificateService.Save` | [WorkCertificateService.cs:39](../../src/OptiPaie.Services/WorkCertificateService.cs#L39) |
| `WorkCertificateService.Delete` | [WorkCertificateService.cs:103](../../src/OptiPaie.Services/WorkCertificateService.cs#L103) |

## Class B — with the month lease (8)

| Operation | File |
|---|---|
| `BatchPayrollService.ConfirmContractEnd` | [BatchPayrollService.cs:202](../../src/OptiPaie.Services/BatchPayrollService.cs#L202) |
| `BatchPayrollService.Run` | [BatchPayrollService.cs:310](../../src/OptiPaie.Services/BatchPayrollService.cs#L310) |
| `BatchPayrollService.Run` | [BatchPayrollService.cs:315](../../src/OptiPaie.Services/BatchPayrollService.cs#L315) |
| `PayrollService.Generate` | [PayrollService.cs:75](../../src/OptiPaie.Services/PayrollService.cs#L75) |
| `PayrollService.Generate` | [PayrollService.cs:80](../../src/OptiPaie.Services/PayrollService.cs#L80) |
| `PayslipRevisionService.Correct` | [PayslipRevisionService.cs:68](../../src/OptiPaie.Services/PayslipRevisionService.cs#L68) |
| `PayslipRevisionService.Cancel` | [PayslipRevisionService.cs:199](../../src/OptiPaie.Services/PayslipRevisionService.cs#L199) |
| `PayslipRevisionService.Restore` | [PayslipRevisionService.cs:262](../../src/OptiPaie.Services/PayslipRevisionService.cs#L262) |

## Class C — online only (33)

| Operation | File |
|---|---|
| `UserService.Create` | [UserService.cs:62](../../src/OptiPaie.Services/UserService.cs#L62) |
| `UserService.Update` | [UserService.cs:111](../../src/OptiPaie.Services/UserService.cs#L111) |
| `UserService.ChangePassword` | [UserService.cs:166](../../src/OptiPaie.Services/UserService.cs#L166) |
| `UserService.ChangeOwnPassword` | [UserService.cs:194](../../src/OptiPaie.Services/UserService.cs#L194) |
| `UserService.Delete` | [UserService.cs:271](../../src/OptiPaie.Services/UserService.cs#L271) |
| `UserService.SetLoginEnabled` | [UserService.cs:371](../../src/OptiPaie.Services/UserService.cs#L371) |
| `LicenseService.Activate` | [LicenseService.cs:83](../../src/OptiPaie.Services/LicenseService.cs#L83) |
| `ActivationState.MarkActivated` | [ActivationState.cs:77](../../src/OptiPaie.Services/Licensing/ActivationState.cs#L77) |
| `CustomerAccountService.SignIn` | [CustomerAccountService.cs:89](../../src/OptiPaie.Services/Licensing/CustomerAccountService.cs#L89) |
| `CustomerAccountService.SignOut` | [CustomerAccountService.cs:114](../../src/OptiPaie.Services/Licensing/CustomerAccountService.cs#L114) |
| `CustomerAccountService.Clear` | [CustomerAccountService.cs:123](../../src/OptiPaie.Services/Licensing/CustomerAccountService.cs#L123) |
| `CustomerAccountService.IssueRecoveryCode` | [CustomerAccountService.cs:139](../../src/OptiPaie.Services/Licensing/CustomerAccountService.cs#L139) |
| `LicenseGrantFile.Write` | [LicenseGrantFile.cs:67](../../src/OptiPaie.Services/Licensing/LicenseGrantFile.cs#L67) |
| `LicenseGrantFile.Clear` | [LicenseGrantFile.cs:110](../../src/OptiPaie.Services/Licensing/LicenseGrantFile.cs#L110) |
| `LicensingService.ActivateAsync` | [LicensingService.cs:157](../../src/OptiPaie.Services/Licensing/LicensingService.cs#L157) |
| `LicensingService.ActivateOffline` | [LicensingService.cs:198](../../src/OptiPaie.Services/Licensing/LicensingService.cs#L198) |
| `LicensingService.ActivateModuleAsync` | [LicensingService.cs:305](../../src/OptiPaie.Services/Licensing/LicensingService.cs#L305) |
| `SupabaseAuthClient.SignUpAsync` | [SupabaseAuthClient.cs:87](../../src/OptiPaie.Services/Licensing/SupabaseAuthClient.cs#L87) |
| `SupabaseAuthClient.SignInAsync` | [SupabaseAuthClient.cs:90](../../src/OptiPaie.Services/Licensing/SupabaseAuthClient.cs#L90) |
| `SupabaseLicenseBackend.ActivateAsync` | [SupabaseLicenseBackend.cs:35](../../src/OptiPaie.Services/Licensing/SupabaseLicenseBackend.cs#L35) |
| `SupabaseLicenseBackend.ValidateAsync` | [SupabaseLicenseBackend.cs:50](../../src/OptiPaie.Services/Licensing/SupabaseLicenseBackend.cs#L50) |
| `SupabaseLicenseBackend.ActivateModuleAsync` | [SupabaseLicenseBackend.cs:63](../../src/OptiPaie.Services/Licensing/SupabaseLicenseBackend.cs#L63) |
| `TrialService.StartTrial` | [TrialService.cs:65](../../src/OptiPaie.Services/Licensing/TrialService.cs#L65) |
| `OnlineHost.Remove` | [OnlineHost.cs:265](../../src/OptiPaie.Services/Online/OnlineHost.cs#L265) |
| `OnlineHost.ResetDevice` | [OnlineHost.cs:281](../../src/OptiPaie.Services/Online/OnlineHost.cs#L281) |
| `OnlineHost.Complete` | [OnlineHost.cs:425](../../src/OptiPaie.Services/Online/OnlineHost.cs#L425) |
| `OnlineHost.Start` | [OnlineHost.cs:505](../../src/OptiPaie.Services/Online/OnlineHost.cs#L505) |
| `OnlineLine.Start` | [OnlineLine.cs:76](../../src/OptiPaie.Services/Online/OnlineLine.cs#L76) |
| `OnlineMember.SetOwnPassword` | [OnlineMember.cs:187](../../src/OptiPaie.Services/Online/OnlineMember.cs#L187) |
| `OnlineMember.Start` | [OnlineMember.cs:371](../../src/OptiPaie.Services/Online/OnlineMember.cs#L371) |
| `OnlineMember.Record` | [OnlineMember.cs:432](../../src/OptiPaie.Services/Online/OnlineMember.cs#L432) |
| `OnlineMember.Submit` | [OnlineMember.cs:442](../../src/OptiPaie.Services/Online/OnlineMember.cs#L442) |
| `OnlineMember.Complete` | [OnlineMember.cs:687](../../src/OptiPaie.Services/Online/OnlineMember.cs#L687) |

## This PC only (11)

| Operation | File |
|---|---|
| `WindowLifecycleModel.CloseWindow` | [AppShellLifecycle.cs:61](../../src/OptiPaie.Services/Auth/AppShellLifecycle.cs#L61) |
| `BackupService.Restore` | [BackupService.cs:87](../../src/OptiPaie.Services/BackupService.cs#L87) |
| `ConfigurationService.SetLegalDeductionsEnabled` | [ConfigurationService.cs:62](../../src/OptiPaie.Services/ConfigurationService.cs#L62) |
| `DemoDataSeeder.Seed` | [DemoDataSeeder.cs:117](../../src/OptiPaie.Services/DemoDataSeeder.cs#L117) |
| `DemoDataService.Delete` | [DemoDataService.cs:145](../../src/OptiPaie.Services/DemoDataService.cs#L145) |
| `OwnerSetupService.CreateOwner` | [OwnerSetupService.cs:109](../../src/OptiPaie.Services/Startup/OwnerSetupService.cs#L109) |
| `OwnerSetupService.MarkEstablished` | [OwnerSetupService.cs:183](../../src/OptiPaie.Services/Startup/OwnerSetupService.cs#L183) |
| `DeviceReportStore.Save` | [DeviceReports.cs:346](../../src/OptiPaie.Services/TimeClock/DeviceReports.cs#L346) |
| `ZkClock.SetClock` | [ZkClock.cs:267](../../src/OptiPaie.Services/TimeClock/ZkClock.cs#L267) |
| `GitHubReleaseChannel.ApplyAndRestart` | [GitHubReleaseChannel.cs:120](../../src/OptiPaie.Services/Updates/GitHubReleaseChannel.cs#L120) |
| `VersionJsonReleaseChannel.ApplyAndRestart` | [VersionJsonReleaseChannel.cs:141](../../src/OptiPaie.Services/Updates/VersionJsonReleaseChannel.cs#L141) |

## Writes nothing (6)

| Operation | File |
|---|---|
| `DasLineBuilder.Put` | [DasEncoder.cs:33](../../src/OptiPaie.Services/Cnas/DasEncoder.cs#L33) |
| `None.Record` | [DeferredAuditSink.cs:23](../../src/OptiPaie.Services/DeferredAuditSink.cs#L23) |
| `None.Submit` | [OnlineLeft.cs:29](../../src/OptiPaie.Services/Online/OnlineLeft.cs#L29) |
| `CompanyValidator.Validate` | [CompanyValidator.cs:10](../../src/OptiPaie.Services/Validation/CompanyValidator.cs#L10) |
| `EmployeeValidator.Validate` | [EmployeeValidator.cs:11](../../src/OptiPaie.Services/Validation/EmployeeValidator.cs#L11) |
| `PayrollElementValidator.Validate` | [PayrollElementValidator.cs:11](../../src/OptiPaie.Services/Validation/PayrollElementValidator.cs#L11) |

## Notes

- An employee's full erase (`EmployeeService.Erase`, 1.67.0) is Class A: it travels as an explicit, authored delete and is applied at the office through `EmployeeEraser` (30-day employee bin), never because a row is missing.
- The time-clock device link (`TimeClockService`) is Class A for what it writes in the database; reading the device itself needs the device on the same network as that PC.
- Settings of one company (`SettingsService`, work calendar, pay period, holidays, leave types) are Class A; settings of one PC (language, theme, account) never travel.
