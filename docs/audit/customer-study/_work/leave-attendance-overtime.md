# Leave, attendance and overtime: a customer-side test with real numbers

**Date:** 30 November 2026. **Version tested:** 1.45.3 (commit e74f062).

## How it was tested
- Every number below comes from the program's own services and screen view-models. They ran on a temporary database; the live database was never opened. The harness also checked that opening the live database from a test process is refused.
- **Harness:** `tests/OptiPaie.UiTests/CustomerStudyLeaveAttendanceHarness.cs`. It is marked [Explicit] and lives in the audit worktree. Nothing under `src/` was changed.
- **Raw output:** `docs/audit/customer-study/_work/leave-attendance-overtime-run.txt`, in this folder.
- **Licence:** on an unlicensed temporary database the licence gate reports attendance and leave as switched off. To model a paying customer, the harness built the same `BatchPayrollService` the app uses, with every module switched on. Payslips were computed by `BatchPayrollService.BuildRequest` and `PayrollService.Preview`/`Generate`, the same path as the "run the whole month" button. One batch run was saved and read back from the archive.
- **Salaries:** a plain base salary (50 000 DA, or 40 000 DA for the guard) with no bonuses, so every difference comes from leave or attendance.
- **Settings:** all at their defaults unless a case says otherwise. The weekend is Friday and Saturday; days are prorated on the real number of days in the month.

---

## The answer to "the leave section does not really calculate"

The customers are partly right, and the numbers explain why they feel it.

**What the program does calculate:**
- The annual right: 2.5 days per month, capped at 30.
- The working days inside a leave request.
- A refusal when the balance is too low.
- For unpaid leave, a reduction of the base salary on the payslip, with no manual step.

**What it does not calculate:**
- **No money.** It never computes the leave pay (the 1/12 indemnity). Annual leave and sick leave leave the payslip exactly as it would be for a full month worked. No line says "congé". Nothing visible happens.
- **No reliquat.** Unused days do not carry into the next year.
- **No southern bonus.** There is no setting for the extra days of the southern wilayas.
- **No recovery credit.** Working a rest day or a public holiday earns nothing.
- **A misleading balance.** The figure is the whole year's right shown in advance: 25 days in April for someone hired in March. A real "earned to date" figure does not exist.
- **Sick leave paid in full by default.** The employer keeps paying the salary, and nothing handles the CNAS daily allowance.
- **Saved payslips are never corrected.** A leave approved after the payslip was saved changes nothing, and I found no warning.
- **Attendance and overtime produce no money at all.** Overtime hours, rest days worked and public holidays worked are stored and counted, and the payslip stays the same to the centime.

---

## The cases, with the program's numbers

### Case 1. Hired 15 March 2026: how many days on 31 December 2026?

**What the program shows:**
- 2026 balance: **25 days acquired**. It is computed automatically from the hire date; nobody types it.
- Month detail: March to December at 2.5 days each.

**The catches:**
- **The figure is not "to date".** The balance takes a year, not a date. It shows the same 25 days in April as in December.
  - Proof: two weeks after hiring, annual leave from 1 to 30 April 2026 was **approved**, at 22 days counted. The balance was then 25 acquired, 22 taken, 3 left.
  - At that point he had earned about 2.5 days.
  - The year 2027 already shows 30 days available today.
- **The first-month rule (art. 44) is an option, off by default.**
  - Switched on, the balance becomes **22.5 days**: 15–31 March has 13 working days, which is 15 or fewer, so March counts zero.
  - The month-by-month detail screen ignores that option and still shows 2.5 for March.
- **The 1 July to 30 June reference period is an option, off by default.**
  - Switched on for the same employee, 2026 shows 10 acquired, 22 taken, and **minus 12 available**.
  - Turning the option on does not re-check leave already approved.
- **Leave is counted in working days by default.** The 30 days of art. 41 are calendar days, but the default skips Friday and Saturday. 1–30 April counted as 22 days. Under calendar counting it would be 30, more than his 25, and would be refused. A calendar-day option exists but is off by default.

### Case 2. 2.5 days per month (Loi 90-11 art. 41)

**What works:** the default is 2.5 days per month with a 30-day cap. It can be changed in Congés → Paramètres (`LeaveSettingsWindow`).

**The scope problem:**
- The rate and the cap are **one value for the whole installation**, not per company.
- Test: I saved 3.33 days per month and a 40-day cap on company B. Company A, never touched, also moved to 3.33, and its full-year employee went from **30 to 39.96 days**.
- The newer legal switches (calendar days, art. 44, July–June, unpaid months, strict CNAS) are per company. The rate, the cap and the weekend are not.

### Case 3. Southern wilayas (+10 days, art. 42)

**Not handled.**
- There is no field for a wilaya or zone on the employee or on the company, and no leave setting for it (checked by reflection on `Employee`, `Company` and `LeaveSettings`).
- **First workaround:** raise the global rate. That changes every company and every employee in the installation (Case 2).
- **Second workaround:** add a "Congé Sud" leave type. Nothing computes its 10 days, and nothing limits them.

### Case 4. Reliquat (unused leave carried into the next year)

**Not handled. Each civil year starts from zero.**

| Step | What the program did |
|---|---|
| 2025 | Employee hired 2024 takes 10 days. Balance: 30 acquired, 10 taken, **20 left**. |
| 2026 | 30 acquired, **30 available**. The 20 unused days of 2025 are gone. |
| Request for 1 July – 20 August 2026 (37 days, using reliquat plus 2026) | **Refused**: "Solde de congé annuel insuffisant pour 2026 : demandé 37 j, disponible 30 j." |
| Exit on 30 June 2026 (solde de tout compte) | 15 days acquired, 0 taken, 15 due, daily rate 45 000 / 30 = 1 500, **amount 22 500 DA**. The 20 days owed from 2025 (30 000 DA more at that rate) are ignored. |

There is also **no screen to type an opening balance**. A company that starts using the program mid-career cannot enter its employees' existing leave balances.

### Case 5. Congé de récupération (work on rest days or public holidays)

**The leave type exists, but nothing calculates it.**
- **No credit is earned.** Two rest days worked were recorded in September ("Travail repos/férié"). The balance did not move, and no recovery credit appears anywhere.
- **Nothing limits it.**
  - The 2 recovery days were approved.
  - An employee who **never** worked a rest day was granted **20 days of récupération**, with no limit and no warning. They show as "autres congés 20".
- **It is paid as a normal day.** The 2 days worked on rest days added nothing to the pay (see the overtime section).

### Case 6. Sick leave of 3 days (maladie)

All employees: base 50 000 DA, October 2026 (31 days).

| Situation | Days counted | Days worked / due | Gross | CNAS 9 % | IRG | **Net** |
|---|---|---|---|---|---|---|
| A. No leave (reference) | – | 31/31 | 50 000.00 | 4 500.00 | 4 585.00 | **40 915.00** |
| B. Sick Sun 11 – Tue 13 Oct (default settings) | 3 | 31/31 | 50 000.00 | 4 500.00 | 4 585.00 | **40 915.00** |
| C. Sick Thu 15 – Sat 17 Oct (3 days on the certificate) | **1** | – | – | – | – | – |
| F. Sick 11–13 Oct with the "strict CNAS" option on | 3 | 28/31 | 45 161.29 | 4 064.52 | 3 394.30 | **37 702.47** |

**What these numbers mean:**
- **Default: the employer pays the full salary for sick days.** Under the usual Algerian rule (Loi 83-11), the CNAS pays the daily allowance: 50 % of the daily wage from day 1 to 15, then 100 %. The employer either stops the salary or advances it and is repaid by the CNAS. With the default, the employee can receive both the full salary and the CNAS allowance.
- **The "strict CNAS" option deducts the days, and that is all.**
  - The deduction is 3/31 of the base, 4 838.71 DA.
  - There is no allowance line, no subrogation and no link to the ATS attestation. The work-stoppage dates of the ATS are typed again by hand in the Attestations screen.
- **The option is not retroactive.** B was approved before the option was switched on and still shows the full salary after it.
- **Sick days are counted as working days.** C has a 3-day certificate (Thursday to Saturday) but only 1 day was counted and written into attendance. A sick certificate runs in calendar days.
- **Effect on the leave balance:** none. B shows 30 acquired, 0 taken, and "autres congés 3". That is correct: sick leave counts as time worked under art. 46 and does not reduce the right.

### Case 7. Unpaid leave (congé sans solde) of 3 days

| Situation | Days worked / due | Gross | CNAS | IRG | **Net** |
|---|---|---|---|---|---|
| D. Unpaid Sun 18 – Tue 20 Oct, default basis (real days in the month) | 28/31 | 45 161.29 | 4 064.52 | 3 394.30 | **37 702.47** |
| D. Same, basis "fixed thirtieths" | 27/30 | 45 000.00 | 4 050.00 | 3 356.50 | **37 593.50** |
| D. Same, basis "working days" | 18/21 | 42 857.14 | 3 857.14 | 2 870.00 | **36 130.00** |

**Results:**
- **Deduction:** the pre-payroll review shows 4 838.71 DA on the default basis.
- **Leave balance:** unchanged at 30, with 3 shown as unpaid.
- **Unpaid months still earn leave by default.** The "unpaid months do not accrue" option (art. 46) is off.
- **Bonuses are not reduced.** The deduction reduces only the base salary. A fixed-amount bonus (transport, risque, responsabilité) would stay whole; that follows from the engine logic and was not run with bonuses.

### Case 8. Does an approved leave change the payslip by itself?

**Yes, at the moment the payslip is computed. No, once it has been saved.**
- **The batch run saved and archived these payslips:**
  - Unpaid leave employee: 28 days, net **37 702.47**.
  - Strict-CNAS sick employee: net **37 702.47**.
  - Annual-leave employee (10 days): net **40 915.00**, the same as the reference.
  - Nobody had to type anything. Approval writes the days into attendance, and payroll reads attendance.
- **The archived payslips show only one line, "Salaire de base".**
  - Nothing on the fiche says that the employee was on leave, how many days, or why the base is lower.
  - For annual leave there is no "indemnité de congé payé" line. A catalogue element with that name exists, but it is a fixed amount the accountant must type.
- **Late approval:** employee G's payslip was saved (net 40 915.00), and **then** 3 unpaid days were approved for the same month. The saved payslip stayed at **40 915.00**, while a fresh calculation gives 37 702.47. I found no warning; I could not locate a notification query to confirm there is none.

### Side finding: the hiring month is paid in full

- **A mid-month hire is paid the full month.** The employee hired on 15 March 2026, with attendance untouched, gets **50 000.00 gross for March**, exactly like a full-month employee.
- **Switching the company to the "working days" basis does not help.** The program then counts 13 workable days and 13 worked, so the result is again **50 000.00**.

---

## Le pointage (attendance)

### Test: 30 employees, November 2026
The 20 demo employees plus 10 added, using the daily "Aujourd'hui" screen (`AttendanceDailyViewModel`).

**What the daily screen does by default:**
- **It shows everyone as Present without saving anything.** On 2 November it lists 30 rows, all "Présent", with the summary line "Présents 30". After opening it, the database holds **0 records** for that day.
- **Clicking "Présent" saves nothing either.** It erases the day's record.
- **November gives 21 days with a list and 9 days with a banner** (rest day or holiday). That makes 630 employee-days without a single click.

**Recording the month:**
- **Exceptions cost 7 clicks.** Two absences, two late arrivals and one half day took 7 clicks, because "late" and "half day" sit behind a "…" button.
- **Recording every day costs 630 clicks.** The month grid (matrix) paints one cell per click: 30 employees × 21 working days. No fill-a-row or fill-a-column command was found in the matrix view-model.

**What payroll then does:**
- **Nothing recorded at all:** all 30 are "no attendance" and the review does not stop. Everybody is paid the full month. A company that never opens attendance is paid full month every time.
- **After the 5 exceptions:**
  - Only the 4 employees with an exception count as "recorded". The other **26 are flagged "Aucune présence saisie — mois complet supposé"** (no attendance entered, full month assumed). They were in fact present: that is what the daily screen showed.
  - The review stops the run (NeedsReview = true).
  - The batch plan lists 26 warnings and 4 OK.
  - Deductions found: 2 absences = **2 900.00 DA** (42 000 + 3 × 500 = 43 500 base, 2/30), and one half day = **766.67 DA**.
- **The trap:** if you use the screen the way it is designed (touch only the exceptions), the payroll review then warns about the people you did not touch.

**Other behaviour found:**
- **Evening shifts are marked late.** Arrival times are compared with one company start time (08:00 with 10 minutes' tolerance). An 18:00 start was saved as **"Retard"** (late).
- **A night shift that crosses midnight cannot be entered.** 20:00 → 06:00 is **refused**: "L'heure de sortie doit suivre l'heure d'arrivée." The nearest that can be saved is 18:00 → 23:59, which gives 5.98 hours.
- **Hours are stored but not paid.** Hours worked flow into the payslip record (29.98 h for the guard), and the CNAS DAS uses them. They never change any amount.

### The seven questions

**a. What it actually does**
- A daily list (present by default), a month grid where you paint statuses, and an employee detail screen with arrival and departure times.
- It computes hours, late minutes and "overtime" (hours above 8 per day).
- Unjustified absences and half days reduce the base salary in payroll. Approved leave writes its own days.

**b. What an Algerian company needs that it does not do**
- Night shifts across midnight, and more than one shift or start time.
- A daily screen that stores "present" so that a recorded month is really recorded.
- A fill-the-month or bulk action in the grid.
- Holiday and rest-day work that actually pays.
- Any import from a time clock (none found).
- Absences that reduce bonuses paid per day worked (panier, transport).
- Religious holidays pre-filled: only the 5 fixed civil holidays are pre-filled. Aïd, Mawlid, Awal Muharram and Achoura must be typed every year.

**c. Does it calculate?**
- **Yes:** it calculates hours, lateness and the absence deduction on the base salary.
- **Partly:** overtime hours are counted but not paid.

**d. Is it connected?**
- **To payroll:** through absences and half days only. Overtime, rest-day work and holiday work are not used.
- **To leave:** approval writes the days into attendance.
- **To CNAS:** only the hours-worked figure.

**e. Reports**
- "Synthèse de présence" in the reports library (present, absent, late, leave, hours, overtime hours).
- From the attendance screen: "Feuille de présence", "Récapitulatif de présence" (days due, worked, absent, leave, half days, late, deduction) and the period synthesis PDF.

**f. Prints, and are they legally usable?**
- The three attendance PDFs above. They are internal documents, which is acceptable because no official form is imposed for attendance.
- They are not an overtime register an inspector could check: there is no overtime column with a rate or amount, and no signature block was seen in the code. I did not render these PDFs.

**h. Score: 4/10**
- The absence deduction is automatic and correct on the base salary, and the daily screen is fast.
- Points lost for: no night shifts, "present" not being stored (which makes the review flag the wrong people), one start time for everyone, no bulk fill, rest-day and holiday work that pays nothing, and religious holidays to be typed every year.

---

## Les heures supplémentaires et les jours spéciaux (overtime and special days)

### Test: a night guard in May 2026
Base 40 000 DA. He works Friday 15 May (weekly rest) and Aïd el-Adha (27 and 28 May, which had to be **added by hand** as holidays).

| What was recorded | Net |
|---|---|
| Reference guard, nothing recorded | **34 128.00** (gross 40 000.00, CNAS 3 600.00, IRG 2 272.00) |
| Friday and both Aïd days marked "Travail repos/férié" | **34 128.00**, identical |
| Same, after setting "taux jour de repos/férié" = 2 in the work calendar (saved, read back as 2) | **34 128.00**, identical: the rate is stored and never used |
| Plus 8 overtime hours from clock times (08:00–20:00 and 07:00–19:00, 4 h each) | **34 128.00**, identical. The 8 h appear only as text. |
| Overtime element assigned to the guard: 8 h × 346.16 DA (hourly rate × 1.5 = 2 769.28) | **34 128.00**. The payslip line reads **"Heures supplémentaires 50 % +0.00"**. |
| The same element sent to the engine with its quantity and price directly (no screen does this) | 36 068.44 (gross 42 769.28): the engine can compute it |
| What the accountant must do: type a manual line "3 days × 8 h × hourly rate × 2" (11 077.14) | 41 630.60 (gross 51 077.14) |

**What the program does on those special days:**
- **The daily screen shows nobody on those days.**
  - On Friday 15 May it shows "Jour de repos — rien à saisir" (rest day, nothing to enter).
  - On 27 May and 1 May it shows "Jour férié" (public holiday) with **0 rows**.
  - The guard who is working cannot be recorded there. Only the month grid accepts it.
- **There is an overtime setting that does nothing.** `Settings.GetOvertimeMajoration()` returns 0.5 (50 %), and no code anywhere uses it.

**How overtime is actually paid:**
- The catalogue ships "Heures Supplémentaires" and "Prime de Nuit" as quantity × unit price elements, but both payroll paths ignore the quantity and price.
  - The single payroll screen takes only the typed amount. With no amount it shows base 0,00 and amount 0.00.
  - The batch run does the same and puts 0.00 on the payslip.
- The only way that produces money is to **type the amount by hand** on the payroll grid. You enter a Base (hours × hourly rate) and a Taux (1.5 or 2); the program multiplies them.
- The same zero would hit "Prime de Panier" (also quantity × price) if it were set up with quantity and price; this was not run.

**Legal multipliers:**
- **Confirmed in law:** Loi 90-11 (art. 32) sets overtime at no less than +50 % of the normal hourly wage. Rest-day and holiday work gives a right to compensatory rest.
- **Not confirmed in law:** I cannot confirm 75 % and 100 % as legal minimums. They are company or collective-agreement practice.
- **What the program does:** applies **no** multiplier at all, neither 50 %, 75 % nor 100 %.

**Night work:**
- No night-hour concept.
- No automatic night bonus. "Prime de Nuit" is a typed line.
- A shift that crosses midnight is refused.

**Public holidays:**
- There is a calendar.
- The 5 fixed civil holidays are pre-filled.
- The religious holidays must be added each year by hand.
- Holidays are used to count leave days (if the company option is on), to compute workable days, and to hide the daily list.

### The seven questions

**a. What it actually does:** it counts hours above 8 per day from arrival and departure times and shows that total as text. Paying overtime means typing a line by hand on the payroll grid.

**b. What an Algerian company needs that it does not do**
- Overtime paid from attendance.
- Rates of 50/75/100 % by type of day.
- Night hours and night shifts.
- Holiday and rest-day premiums.
- Compensatory rest credited automatically.
- A weekly 40-hour view: overtime is per day only, against 8 hours.
- An annual overtime ceiling check.

**c. Does it calculate?** No money at all. It only counts hours.

**d. Is it connected?** No. It is an island. The hours never reach a payslip amount, and the rest-day rate and the 50 % setting are never read.

**e. Reports:** NONE dedicated to overtime. An "H. supp." hours column appears in the attendance synthesis.

**f. Prints:** NONE dedicated. Overtime typed by hand appears on the fiche de paie as an ordinary line.

**h. Score: 1/10**
- The only point: the payroll grid lets an accountant type Base × Taux.
- Everything an Algerian company expects from an overtime module is missing, and a setting and a rate that look like they work are ignored.

---

## Les congés (leave)

**a. What it actually does**
- Leave requests with a draft → pending → approved / refused / cancelled workflow.
- A catalogue of 12 types: annual, sick, maternity 150 days, unpaid, récupération, family events of 3 days, Hadj once per career.
- Working days counted inside a request, and the yearly right computed from the hire date (2.5 per month, cap 30).
- A refusal when the balance is short, and a check for overlapping requests.
- On approval, the days are written into attendance, so that payroll sees unpaid leave.

**b. What an Algerian company needs that it does not do**
- The leave pay: the 1/12 indemnity of art. 52, or at least the better of 1/12 and the maintained salary.
- Reliquat and carry-over.
- An opening balance when a company starts using the program.
- The southern wilayas' extra days (art. 42).
- A right "earned to date" instead of the full year in advance.
- Calendar-day counting as the default.
- A rate and cap per company.
- The CNAS sick allowance (IJ), and an ATS fed from the sick leave.
- Recovery days credited from rest-day work.
- A solde de tout compte that includes earlier years and uses 1/12 of pay, not salary ÷ 30.

**c. Does it calculate?**
- **Yes:** the yearly right in days, the days inside a request, and the balance check.
- **No:** it does not calculate a single dinar of leave pay. Récupération and southern days are only stored.

**d. Is it connected?**
- **To payroll:** yes, through attendance, but only unpaid leave (and sick leave with the strict option) changes an amount, and nothing changes a payslip that was already saved.
- **To CNAS:** no.

**e. Reports**
- "Passif de congés" (right, taken, pending, remaining, in days with no DA amount).
- A "Soldes de congés" PDF.
- A month-by-month accrual detail.
- An absence calendar window.

**f. Prints, and are they legally usable?**
- Three PDFs: "Décision de congé", "Attestation de solde de congé" and "Reliquat de congé (solde de tout compte)".
- They are fine as internal HR papers, in French and Arabic, with "Signature et cachet".
- Missing from all three (read from the document code, not rendered): employer identifiers (NIF, address, CNAS number), the employee's job and matricule, the reference period and the return-to-work date.
- The solde de tout compte figure is wrong whenever a previous year's days are still owed (Case 4), so it should not be handed to a leaving employee as it is.

**h. Score: 4/10**
- The day counting, the workflow and the automatic deduction of unpaid leave work.
- Points lost for: no leave pay, no carry-over, no opening balance, no southern days, the balance shown in advance, sick leave paid in full by default, recovery days granted without any credit, and saved payslips never corrected.

---

## Summary table

| Case | Program's result |
|---|---|
| 1. Hired 15/03/2026, days on 31/12 | 25 days, computed automatically (22.5 with the art. 44 option). The same 25 are shown in April, and 22 days were granted 2 weeks after hiring. |
| 2. 2.5 days per month | Yes, the default. It can be changed in Congés → Paramètres, but the value is global: changing it on one company changed every company (30 → 39.96). |
| 3. Southern wilayas | Not handled. |
| 4. Reliquat | Not handled: 20 unused days are lost; a 37-day request is refused at 30; the exit payment ignores 30 000 DA owed. |
| 5. Récupération | Type exists. No credit earned. 20 days granted to someone who never worked a rest day. |
| 6. Sick 3 days | Default: net unchanged at 40 915.00, employer pays everything. Strict option: 37 702.47. A Thursday-to-Saturday certificate counts 1 day. No CNAS allowance. |
| 7. Unpaid 3 days | Net 37 702.47 (default basis), 37 593.50 (thirtieths), 36 130.00 (working days). |
| 8. Approved leave → payslip | Automatic when the payslip is computed. A payslip saved earlier stays wrong (40 915.00 instead of 37 702.47). The fiche shows no leave line. |
| Attendance untouched | Full month for everyone, no review stop. |
| Daily screen | Everyone shown present, nothing saved. Using it for exceptions only makes the review flag 26 of 30 as "no attendance". |
| Guard: Friday + 2 holidays + 8 h overtime | Net 34 128.00, identical to a guard who did nothing extra. |

**Scores:** Les congés **4/10** · Le pointage **4/10** · Les heures supplémentaires **1/10**

## What I could not verify
- I did not render the leave and attendance PDFs; their content was read from the document code.
- I did not run the matrix grid's interactive painting. The 630-click figure comes from its one-click-per-cell command, and no bulk fill command exists in its view-model.
- I could not confirm whether any notification warns about a leave approved after a payslip was saved. No such query was found through the notification service.
- On an unlicensed temporary database the app's own Batch and payroll screen ignore attendance, because the licence gate is off. All payroll figures above model a licensed customer.
- The Aïd dates (27–28 May 2026) were entered as assumptions, because the program does not provide them.
