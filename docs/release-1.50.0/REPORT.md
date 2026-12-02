# OptiPaie PRO 1.50.0: release report (staged, not published)

**Every part of this brief is done.** Two things are still missing before publishing; they are at the end of this report.

Date: 2 December 2026.

**Code**
- Code commit: `f6987f8`. The program reports `1.50.0+f6987f8`.
- This report, the guide and the images are in a separate docs-only commit.

**Nothing published**
- `installer/version.json` not touched;
- nothing pushed;
- no GitHub release.

**How the work was done**
- Everything ran on copies in a sandbox folder, never on `%AppData%\OptiPaie DZ`; the data path was checked before every launch.
- The program was driven only through its accessibility controls, by window handle, after the sandbox process id was confirmed.
- PDFs were rendered to images inside the sandbox. None was opened in a viewer and none was saved to the Desktop.

---

## Step 0: the upgrade from every released version (this blocked publishing)

**Released versions 1.44.0 to 1.48.0:** 1.44.0, 1.44.1, 1.45.0, 1.45.1, 1.45.2, 1.45.3, 1.46.0, 1.47.0, 1.48.0.

**Where each program came from**
- Eight of them are the published installers, unpacked.
- 1.44.0 was not on this PC, so it was built from its tag `v1.44.0`. It has the same database steps as 1.44.1, the last one being step 44.

**What each version's database contains.** Each version created and filled its own database with its own program:
- 12 employees with contracts;
- a month of attendance;
- 3 leave requests approved and 1 pending;
- 4 loans and 4 advances;
- 1 cash repayment;
- 36 payslips (September, October, November 2026).

Each database was then opened with the final 1.50.0 program.

| From version | Step before | Step after | Backup taken first | Loans unchanged | Payslips unchanged | Leave unchanged | Net total before | Net total after | Owed before → after |
|---|---|---|---|---|---|---|---|---|---|
| 1.44.0 | 44 | 48 | yes | yes (0 diff.) | yes (0 diff.) | yes | 1 401 296,85 | 1 401 296,85 | 120 000 → 120 000 |
| 1.44.1 | 44 | 48 | yes | yes | yes | yes | 1 401 296,85 | 1 401 296,85 | 120 000 → 120 000 |
| 1.45.0 | 45 | 48 | yes | yes | yes | yes | 1 401 296,85 | 1 401 296,85 | 120 000 → 120 000 |
| 1.45.1 | 45 | 48 | yes | yes | yes | yes | 1 401 313,92 | 1 401 313,92 | 120 000 → 120 000 |
| 1.45.2 | 45 | 48 | yes | yes | yes | yes | 1 401 313,92 | 1 401 313,92 | 120 000 → 120 000 |
| 1.45.3 | 45 | 48 | yes | yes | yes | yes | 1 401 313,92 | 1 401 313,92 | 120 000 → 120 000 |
| 1.46.0 | 46 | 48 | yes | yes | yes | yes | 1 401 313,92 | 1 401 313,92 | 120 000 → 120 000 |
| 1.47.0 | 46 | 48 | yes | yes | yes | yes | 1 401 313,92 | 1 401 313,92 | 120 000 → 120 000 |
| 1.48.0 | 47 | 48 | yes | yes | yes | yes | 1 401 313,92 | 1 401 313,92 | 120 000 → 120 000 |

**Notes on the table**
- **What « unchanged » means.** Each loan (granted, repaid, still owed, status), each payslip's net and each employee's leave balance (entitled, taken, pending, remaining, available) was read through the program's own screens' logic before (old program) and after (1.50.0). The two lists are equal line by line.
- **Database files.** Every file passed SQLite's integrity check, and every backup holds the old step and the 36 payslips.
- **Why the net total changes at 1.45.1.** From 1.45.1 the programs compute 1 401 313,92 instead of 1 401 296,85. That is the 1.45.1 tax-base correction applied by those versions when they made their own payslips. Before and after the upgrade are identical in every row.
- **Old data that 1.50.0 does not correct.** In every version up to 1.48.0, the employee who paid his November instalment in cash still had it withheld on his November payslip. That is the defect 1.49.0 fixed. The upgrade does not rewrite old payslips, so that line stays as it was. Only new months are protected.

**Your own data.** A copy of your database, taken this morning, is at step 45 (1.45.x), with 22 payslips and 4 loans. Upgraded with 1.50.0:
- step 45 → 48, backup `pre-migration-v45-….db` taken;
- 22 payslips, net total 923 338,81 before and after;
- the program's view (loans, payslips, leave) read by 1.45.2 before and by 1.50.0 after: 44 lines, **0 differences**.

One 1 000 DA loan belongs to an employee of a company deleted earlier. Both 1.45.2 and 1.50.0 hide it the same way; this predates this work.

**If the upgrade is interrupted halfway.** I killed the program at ten different moments during the upgrade of the 1.44.0 database: 0, 10, 20, 30, 40, 60, 80, 150, 300 and 600 ms after the backup started.
- The database is updated **one step at a time**, and each step is all-or-nothing.
- After every interruption the file was intact (integrity check « ok »). It stood either at the old step (44) or at a finished middle step (45).
- Opening the program again finished the remaining steps: step 48, **0 differences in money**.
- So an interrupted upgrade needs nothing from the customer except opening the program again.

**Is the backup enough to go back?**
- In 9 of the 10 cases the backup was complete (step 44, 36 payslips).
- In one case the program was killed **while the backup itself was being written**. That backup file was incomplete. But the database had not been touched yet, and the next opening took a new, complete backup.
- The backup sits in the data folder under `Backups\pre-migration-v<step>-<date>.db`. It is restored from Paramètres (owner only). The program refuses a damaged file.
- **Not tested:** going back to the OLD version, which means reinstalling the old program and then restoring this backup. I did not run it.

Files: `migration-paths-1.50.0.json`, and the before/after snapshots in the sandbox.

---

## Step 1: the payroll panel with tick boxes

**Where.** In « Traiter tout le mois », above « Lancer le traitement », one panel:
- « 3 employé(s) ont une avance ou une échéance ce mois »
- « 49 491,00 DA seront retenus »

Then one line per loan or advance, each with a tick box. Each line shows:
- the employee, the type and « échéance n / N » (or « plafonné » when the minimum kept by the worker limits it), and the amount;
- underneath: « net après retenue » or « reporté au mois suivant ».

**Behaviour**
- **Every box is ticked by default.** A normal month is still one click: « Lancer le traitement ».
- **Unticking a box is one click.** No dialog, no confirmation. That instalment is postponed to the next month.
- **The totals at the top recompute at once:** unticking HADDAD took 49 491,00 to 39 491,00.
- **When nobody owes anything,** the panel is not shown.

**Where the postponement is recorded**
- It is written when « Lancer le traitement » is pressed, as a line in the loan's record. It changes nothing in what is owed.
- It shows in four places:
  - the schedule (« ⏸ 12/2026 reportée 10 000 »);
  - the payslip's « Prêts et avances » box (« reportée », retenu 0,00, reporté 10 000,00);
  - the employee profile;
  - the next-instalment column of « Suivi des avances ».
- The next month takes it.
- It is not counted as late.
- Deleting that month's payslip does not cancel it.
- A month already withheld cannot be postponed: the program refuses with a sentence.

**At 1366 × 768.** The window is 640 units tall and can never be taller than the screen's usable height. Here it sat from 77 to 717, inside the 720 left by a taskbar. The panel, the summary line and the buttons are all visible; the employee list scrolls instead.

**Proof**
- `img/panel-1-three-employees.png`: the panel with three employees: GHERBI loan 1/3; HADDAD advance 1/1, net after 23 352,38; TOUATI capped 29 491,00, 30 509,00 carried.
- `img/panel-2-haddad-unticked.png`: HADDAD unticked: « reportée », 0,00, 10 000,00 carried; total 39 491,00.
- `img/panel-3-run-results.png`: after the run: HADDAD paid 33 352,38 with nothing withheld.
- The payslips:
  - `img/panel-4-payslip-haddad-fr.png`: HADDAD in French;
  - `img/panel-5-payslip-haddad-ar.png`: HADDAD in Arabic;
  - `img/panel-6-payslip-touati-fr.png`: TOUATI in French, capped.
- Tests: 3 new (postpone → nothing withheld → taken the next month → loan settled; undo before the run; deleting the payslip keeps the postponement).

**Screen change elsewhere.** The two columns « Retenues prêt / avance » and « Net prévu » were removed from the employee list, and the long loans sentence from the status line. The panel shows them.

---

## Step 2: the report, three numbers and one table

**Where.** One new menu entry, « Suivi des avances », under « Prêts & avances ». No tabs.

**The three figures**, each alone at the top:
1. « Avances et prêts accordés ce mois »;
2. « Total remboursé ce mois », with underneath « sur la paie · en espèces · au départ »;
3. « Total encore dû », for the whole company, today.

**The table:** Employé · Accordé · Remboursé · Reste dû · Prochaine échéance, and a « Total » row.

**What you can do**
- choose the month;
- search by name;
- filter « Tous / En cours / Soldés »;
- « Imprimer »: one language, the program's, French or Arabic. It prints the same way as the end-of-service paper: every Arabic text and every amount in its own cell;
- « Exporter (Excel) »: real numbers, not text.

**The figure is my choice; please confirm it.** Figure 1 counts advances AND loans granted this month. Advances alone would not reconcile with the table, which lists both.

**Reconciliation**, December 2026 in the sandbox (`report-reconciliation.txt`):

| | Figure | Sum of the column | Other check |
|---|---|---|---|
| Granted this month | 115 000,00 | 30 000 + 10 000 + 15 000 + 60 000 = 115 000,00 | |
| Repaid this month | 39 491,00 | 10 000 + 0 + 0 + 29 491 = 39 491,00 | payslips 39 491 + cash 0 + end of service 0 |
| Still owed | 75 509,00 | 20 000 + 10 000 + 15 000 + 30 509 = 75 509,00 | the loans' own total: 75 509,00 |

A test checks the same rule on another month, with a cash repayment.

**Proof:** `img/report-1-screen.png`, `img/report-2-print-fr.png`, `img/report-3-print-ar.png`. The Arabic print reads correctly.

---

## Step 3: fewer clicks to give an advance

**Before: 9 clicks**
1. « Prêts & avances »
2. « Nouveau prêt »
3. open the employee list
4. pick the employee
5. open the type list
6. pick « Avance »
7. click « Montant »
8. click « Mensualité »
9. « Enregistrer »

**Now: 5 clicks**, counted on screen on the sandbox:
1. « Prêts & avances »
2. « Nouvelle avance ou prêt »
3. open the employee list
4. pick the employee
5. « Enregistrer »

**What made the difference**
- « Avance » is the default type, shown as two buttons instead of a list.
- « Mensualité » fills itself with the amount for an advance. It stays visible and can be changed.
- The cursor goes to « Montant » by itself after the employee is picked. The check confirmed the keyboard focus was on « Montant » with no click.

**Nothing removed.** Every field is still on screen. The sentence before saving is complete: the month, the amount, the projected net (« 24 586,40 DA au lieu de 39 586,40 DA »), and for a loan the schedule. The dialog was made taller so this sentence is no longer cut off.

A loan in instalments takes 7 clicks: the same 5, plus « Prêt » and « Mensualité ».

**Proof:** `img/clicks-1-loans-screen.png` to `img/clicks-4-saved.png`.

---

## Step 4: the usage guide

**`C:\Users\PC\Desktop\OptiPaie PRO\docs\release-1.50.0\GUIDE-SLF.md`**

- Ten numbered steps in simple Arabic, with one image per step in `guide/`, from the sandbox with demo names.
- Buttons are named in French, exactly as they appear on screen.
- It answers the seven questions: an advance (2), a loan in instalments (3), what the month run says (4), postponing one instalment (5), how much is still owed per worker and in total (8), cash repayment (9), and a worker who leaves owing money (10).
- It is written in simple standard Arabic, not in Darija. Tell me if you want a Darija version for WhatsApp.
- Image 10, the Arabic end-of-service paper, comes from the 1.49.0 sandbox. That screen did not change in 1.50.0.

---

## Step 5: version, build, checks on the final binaries

| Check | Result |
|---|---|
| Version | `Directory.Build.props` 1.50.0; program `1.50.0+f6987f8`; Setup.exe and Update.exe 1.50.0.0; MSI 1.50.0.0 |
| Test suite | **2 040 passed, 0 failed** (2 036 before + 4 new). UI suite: 29 passed, 0 failed, 1 skipped (same machine-dependent test as before) |
| Clean build | **0 errors; 5 warnings, 5 distinct** (2 × DX1000, 2 × CS0108, 1 × Fody). The same 5 as before: **0 new**. The log prints each twice (10 lines) |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, unchanged; both result files byte-identical to the reference; 21 / 22 match, as before |
| Money balance while money is still owed (end of November) | granted 225 000 = repaid 183 004 + still owed 41 996, **difference 0,00**; payslip lines 153 004 = recorded 153 004. December: 225 000 = 225 000 + 0, 0 problems. File `invariant-1.50.0-final-binaries.txt` |
| Same month on two copies | below |

**Same month on two copies.** One database made by 1.48.0 was copied twice; November 2026 was run with 1.48.0 and with 1.50.0. Files: `same-month-1.48.0.txt`, `same-month-1.50.0.txt`.

| | 1.48.0 | 1.50.0 |
|---|---|---|
| Payslips | 20 | 20 |
| Net total | 766 395,39 | 786 395,39 |
| Employees with a different net | — | **1** |

**The difference explained: BOUZID.** His November loan instalment of 20 000 had already been paid by hand.
- 1.48.0 withheld it again and recorded nothing.
- 1.50.0 (like 1.49.0) does not.
- The 20 000 between the two totals is exactly that line.
- The other 19 payslips are identical to the centime.

**Installer:** `C:\Users\PC\Desktop\OptiPaie PRO\installer\output\OptiPaie PRO Setup.exe`, **159 124 064 bytes**, version 1.50.0.0. Built from `f6987f8`. Also `OptiPaie PRO Update.exe` (37 834 367 bytes) and `OptiPaie PRO.msi` (23 437 312 bytes).

---

## What is still missing before publishing

1. **Installing this Setup.exe over an older version on a real machine.** It needs a person to approve Windows' permission prompt.
   - The database side is tested above for every version.
   - The installer's upgrade itself was last proven when someone installed 1.49.0 over 1.45.2 on this PC. 1.50.0 uses the same installer recipe with a new number, but it has not been installed by itself.
2. **Notice period:** still not in the program (from the previous brief). You decide.
3. **Going back to an older version** (old program + backup) was not tested.
4. **Publishing:** the GitHub release, `version.json` and the announcement are left to you.

**This PC:** 1.49.0 is installed here and your live database has not been opened by me. It will upgrade, with a backup first, the next time OptiPaie opens. That path, from step 45, is tested above on this morning's copy: 0 differences.

1. Is every migration path from 1.44.0 to 1.48.0 green? **Yes.**
2. Is 1.50.0 ready to publish? **No, not yet.** Missing: one real install of this Setup.exe over an older version on a machine, done by a person; and your decision on the notice period.
