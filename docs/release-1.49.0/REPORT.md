# OptiPaie PRO 1.49.0: release report (staged, not published)

Date: 2 December 2026.
Release code: commit `6d1f954`. That hash is stamped in the built program (`1.49.0+6d1f954`).
This report is added in a separate docs-only commit (see "The commit" at the end).

Nothing was published:
- `installer/version.json` was not touched;
- nothing was pushed;
- no GitHub release was made.

How the work was done:
- All tests ran on copies in a sandbox folder, never on `%AppData%\OptiPaie DZ`.
- Every launch checked the data path first.
- The program was driven only through its accessibility controls, addressed by window handle, after the sandbox process id was confirmed.
- Message-box buttons were pressed through MSAA.
- No PDF was opened in a viewer. Each one was rendered to an image.
- Images are in `img/`. They show sandbox demo data only. Neither the Paramètres screen nor the recovery-code screen is included.

---

## Blocker 1: the end-of-service paper printed Arabic backwards (closed)

**Cause.** The PDF library (QuestPDF 2022.12) does not reorder mixed right-to-left and left-to-right text. The old paper put a French label, an Arabic label and a number in one text line, so the Arabic came out reversed.

The payslip never had this problem, because it keeps every Arabic text in its own cell. The fix uses the same rule:
- **Old lines fixed.** Every line of the leave papers (`LeaveDocuments.cs`, `LeaveDoc.Line`) is now split into three separate pieces: the French label, the value and the Arabic label. This also fixes the leave decision and the leave-balance certificate.
- **No numbers-only workaround.** The Arabic words are kept.
- **Language.** The end-of-service paper is now printed in one language, Arabic or French, following the program's language setting.
- **Content.** It contains:
  - the leave owed;
  - the loans and advances: what is still owed, what is taken from the settlement, and the status;
  - the net to pay;
  - the employer's and the employee's signatures.

Proof (rendered images, leaver SLIMANI Ryad: 30 000 DA loan still owed, 25 leave days owed):

| | |
|---|---|
| French paper | `img/b1-settlement-fr.png` |
| Arabic paper | `img/b1-settlement-ar.png` |
| Old lines fixed: leave decision | `img/b1-leave-decision-old-lines.png` |
| Old lines fixed: leave-balance certificate | `img/b1-leave-balance-old-lines.png` |
| The paper printed from the screen (scenario 9) | `img/s9-05-settlement-paper.png` |

Reading the Arabic paper:
- leave allowance 56 666,67;
- loan still owed 30 000,00, taken from the settlement 30 000,00, loan status « مسدّدة » (settled);
- net to pay 26 666,67 DA.

Every Arabic line reads correctly. The amounts are printed as `30000.00 DA`, with no thousands separator and « DA » rather than « دج ». That is a style point, not a reading problem.

**Not done: the notice period.** The brief asked for a leaver with a notice period. The program has no notice period anywhere: no field on the contract, none in the termination dialog, none in the final-settlement calculation. So it cannot appear on the paper. I did not build it. Options:
- (a) add a « préavis » field (days, and worked or paid in lieu) to the termination dialog and a line on the paper;
- (b) add it to the contract as well, so it is filled in automatically;
- (c) leave it out of 1.49.0.

This needs your decision; it is a new feature, not a fix.

---

## Blocker 2: a worker must never receive 0,00 DA (closed)

New setting on the « Prêts et avances » screen: **« Minimum que l'employé garde toujours »**. It has two parts:
- a percentage of the net, **one third** by default;
- an optional floor in DA.

The worker keeps the larger of the two. The deduction stops there, and the rest is carried to the next month. It is shown on the payslip, in the plan and in the schedule. Image: `img/b2-minimum-setting-loans-screen.png`.

The worker is still paid and stays on the transfer list with his real net. The month plan names each employee affected and the amount carried, before the run.

There is also a safety net. If a payslip would withhold more than is recorded on the loans, it is refused (`RecoveryUnmatched`) instead of being saved.

### Scenario 5 re-run on screen: 60 000 DA advance against about 44 000 DA net (TOUATI Lila)

The months were run in this order: October, December, November. November's « Revue avant émission » window held its run back, so December was issued first.

| Month (run order) | Withheld | Net paid | Left after it | Bank list |
|---|---|---|---|---|
| October | 29 491,00 | 14 745,50 (one third kept) | 30 509,00 carried | yes, 14 745,50 |
| December | 29 491,00 | 14 745,50 (one third kept) | 1 018,00 | yes |
| November | 1 018,00 (last line) | 39 566,20 | 0 | yes |

The three withholdings add up: 29 491 + 29 491 + 1 018 = 60 000. In no month was the net 0,00.

- The advance dialog says, before saving, that 29 491,00 will be withheld, 14 745,50 kept and 30 509,00 carried: `s5-01`.
- October plan, before the run: « Minimum garanti appliqué, reporté au mois suivant : TOUATI Lila (30 509,00 DA) »: `s5-02`.
- Results and bank lists:
  - October: `s5-03`, `s5-04`;
  - November, including the « Revue avant émission » window: `s5-06` to `s5-09`;
  - December: `s5-10` to `s5-12`.
- Profile opened right after the October run: 29 491 withheld, 30 509 left, next month November: `s5-05`. **It was correct.**

### Scenario 7 on screen: two advances in the same month (GHERBI Karima)

- Advances of 5 000 and 7 000: `s7-01`, `s7-02`.
- The Paie screen shows **two separate lines**, and the net is 27 586,40: `s7-03`.
- **Defect found here and fixed in 1.49.0.** Changing the month on the Paie screen used to keep the previous month's loan lines, so a month already paid in cash could be withheld again with no record. The lines now reload when the month or year changes: GHERBI November shows none, TOUATI November shows 30 509. Image: `s7-04`. The safety net above also catches it.

### Scenario 9 on screen: the leaver (SLIMANI Ryad)

The steps, in order:
1. Contrats → row « ⋯ » → « Résilier le contrat »: `s9-02`.
2. Reason « Démission ».
3. Question « doit encore 30 000,00 DA… » → Oui (pressed through MSAA): `s9-03`.
4. After the save: the loan is settled from the settlement: `s9-04`.
5. The paper: `s9-05`.

Result: 30 000 of the loan taken from 68 000, net 38 000, loan « Soldé ».

**Not driven by me:** a person at the PC answered the Windows save dialog and the « L'ouvrir maintenant ? » box. The file was saved as `C:\Users\PC\Desktop\ats\Solde_de_tout_compte_SLIMANI_Ryad.pdf` (sandbox demo data) and left there.

### Scenario 10 on screen: deleting a loan that already had deductions

« ⋯ » → Supprimer → Oui. The program refuses, explains why, and keeps the record. That took 5 clicks: `s10-01`, `s10-02`.

### Clicks and seconds

- Scenario 10 took 5 clicks.
- For the other scenarios, each action in the images is one click or one typed field:
  - scenario 5: about 8 clicks to enter the advance, then about 4 per month (open the month run, choose the month, run, close);
  - scenario 7: about 7 clicks per advance;
  - scenario 9: 7 clicks by me, plus the 2 dialogs answered by a person.
- **Seconds were not measured.** The automation waits fixed pauses between steps, so its timing is not a person's timing.

---

## New-buyer walk: installer → licence → first payslip (nothing changed)

Every screen, in order, on the 1.49.0 build:

| # | Screen | Image |
|---|---|---|
| 1 | Installer, licence page (« I agree », Options, Install, Cancel) | `w01` |
| 2 | Installer options | `w02` |
| 3 | Installer progress | `w03` |
| 4 | First launch: licence key or 48-hour trial | `w04` |
| 5 | Main window (trial) | `w05` |
| 6 | Second launch: create the owner account | `w06` |
| 7 | Recovery code (passed, **not captured**: it shows a secret) | — |
| 8 | Main window | `w08` |
| 9 | Paie screen | `w09` |
| 10 | « La paie a été enregistrée… Remboursement de prêt enregistré : 10 000,00 DA » | `w10` |
| 11 | The first payslip, rendered to an image | `w11` |

Notes on the walk:
- The installer buttons are in English, but the licence text is in French.
- A third launch goes straight to the main window.
- « Imprimer » hands the PDF to the default viewer. Under the rules of this work I rendered it instead.
- **Screens that did not exist in 1.48.0: none.** The same walk on 1.48.0 shows the same screens in the same order.
- The owner-account and recovery-code screens are already in 1.48.0.
- The only new screen part in 1.49.0 is the minimum setting on the « Prêts et avances » screen, which is not on this path.

---

## Version, the « 1.19.0.0 » bundle, the installer, the upgrade

**Version.** The version is 1.49.0 everywhere:

| Where | Value |
|---|---|
| `Directory.Build.props` | 1.49.0 |
| Program | `1.49.0+6d1f954` |
| `OptiPaie PRO Setup.exe` | file and product version 1.49.0.0 |
| MSI | ProductVersion 1.49.0.0 |
| Arabic changelog | `docs/CHANGELOG-1.49.0-ar.md` |

**« 1.19.0.0 ».** This number came from a customer's Windows 7 installer log of 23 November 2026, not from our build:
- The 1.43.0 update failed while downloading .NET Framework, so that PC stayed on its old 1.19.0 bundle.
- The bundle version is not typed by hand. `build-installer.ps1` reads it from `Directory.Build.props` and passes it to WiX.
- The bundle built today is 1.49.0.0.
- Nothing in the build needed fixing. That customer needs the full `Setup.exe`, which carries .NET 4.8 offline.

**Installer** (`installer\output\`):

| File | Size | Version |
|---|---|---|
| `OptiPaie PRO Setup.exe` | 159 106 266 bytes | 1.49.0.0 |
| `OptiPaie PRO Update.exe` | 37 817 091 bytes | 1.49.0.0 |
| `OptiPaie PRO.msi` | 23 420 928 bytes | 1.49.0.0 |

**Upgrade over 1.48.0** (sandbox): 1.49.0, extracted from its MSI, was opened on a database made by 1.48.0.
- Automatic backup taken before the migration (schema 47).
- Database moved to schema 48.
- 23 loans:
  - total outstanding 195 000 before and 195 000 after;
  - 0 loans differ.
- The 20 payslips are intact.
- The program reports version 1.49.0.
- Images: `u01` (first launch after the upgrade asks for the owner account, as 1.48.0 does), `u02` (loans screen, 195 000).

**Real install on this PC, by a person, not by me.** At 16:45 someone ran `Setup.exe` here and approved Windows' permission prompt. The installer log confirms it:
- the previous bundle 1.45.2.0 was upgraded;
- the 1.49.0 MSI was installed;
- the old bundle was removed;
- exit code 0.

`C:\Program Files (x86)\OptiPaie PRO\OptiPaie PRO.exe` is now `1.49.0+6d1f954`. **The live database was not opened.** It is still at schema 47 and was last written at 15:10. It will migrate, with an automatic backup first, the next time OptiPaie is opened on this PC.

---

## Checks on the final binaries

| Check | Result |
|---|---|
| Full test suite | **2 036 passed, 0 failed** (baseline 2 030 / 0; 6 new tests). UI suite: 29 passed, 0 failed, 1 skipped (`Bmp_IsNormalised…`, depends on the machine). |
| Clean build | **0 errors, 5 warnings; all 5 are distinct.** 2 × DX1000 (DevExpress evaluation notice), 2 × CS0108, 1 × Fody. The original `5d924ab` has the same 5. |
| Reference payslips | 22 payslips, dump hash `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, unchanged. The dump and the stored-vs-recomputed list are byte-identical to the reference (21 of 22 match; payslip #1 did not match before this work either). |
| Invariant with money still owed (end of November) | Granted 225 000 = deducted 183 004 + remaining 41 996, difference 0,00. Payslip recovery lines 153 004 = recorded on the loans 153 004. |
| Invariant at the end (December) | 225 000 = 225 000 + 0; recovery lines 195 000 = recorded 195 000; ledger problems 0. File: `invariant-1.49.0-final-binaries.txt`. |
| Same month on two copies | See below. |

**Build warnings, corrected wording.** Last session I wrote « 2 distinct warnings ». That was wrong. There are 5 warnings, and no two have the same text. The build log prints each one twice, which is where the 10 lines come from.

**Same month on two copies.** One database built by 1.48.0 was copied twice, and November 2026 was run once with 1.48.0 and once with 1.49.0. Files: `same-month-1.48.0.txt` and `same-month-1.49.0.txt`.

| | 1.48.0 | 1.49.0 |
|---|---|---|
| Payslips | 20 | 20 |
| Net total | 766 395,39 | 786 395,39 |
| Employees with a different net | — | **1** |

The one difference is BOUZID Walid:
- His November loan installment (20 000) had already been recorded as **paid by hand**.
- 1.48.0 withheld it again from his payslip, and recorded nothing on the loan: 20 000 taken from the worker with no trace.
- 1.49.0 does not withhold it.
- This is the « month already repaid by hand » defect listed in the changelog. The 20 000 difference in the totals is exactly that line.
- The other 19 payslips are identical to the centime.

---

## The commit

- The release code is commit `6d1f954` (version 1.49.0, the two blockers, tests, changelog). It is the commit the installer was built from, and its hash is stamped in the program.
- This report and its images are added in **one separate local commit that touches only `docs/release-1.49.0/`**.
- I did not amend `6d1f954`. Amending it would change its hash, and the installed program would then point to a commit that no longer exists.
- Not pushed, not published, `version.json` untouched.

## What is still missing before publishing

1. **Notice period:** not in the program (see Blocker 1). You decide whether 1.49.0 ships without it.
2. **Seconds per scenario:** not measured (see Clicks and seconds).
3. **Publishing itself:** not done, on purpose:
   - upload `Setup.exe` as the GitHub release asset;
   - move `version.json` on `main` to 1.49.0;
   - send the announcement.
4. **This PC:** the live database will migrate when OptiPaie is next opened here, because 1.49.0 is now installed.

**Is 1.49.0 ready to publish? Yes for the two blockers: both are closed and checked on the final binaries. Before publishing, you need to decide on the notice period (not built) and do the publishing steps yourself.**
