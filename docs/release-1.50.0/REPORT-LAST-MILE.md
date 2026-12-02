# OptiPaie PRO 1.50.0 — the last mile (rebuilt, not published)

**Not done: Step 6 (licence keys) stopped before voiding, because only the admin console can read activations. Step 8 (your install) is waiting for you.**
Everything else in this brief is done.

Date: 2 December 2026.

**Code**
- Code commits: `f6987f8` (kept), `eae8511` (Steps 1, 2 and 4).
- Docs commits: `316cf94` (kept), plus this one.
- The program reports `1.50.0+eae8511`.

**Nothing published**
- `version.json` untouched;
- nothing pushed;
- no release.

---

## Step 1: notice period, a field and nothing more

**What was added**
- **One nullable column** on the contract: migration 0049, additive.
- **The contract form:** « Préavis (jours) » / « مهلة الإشعار (أيام) ».
  - Empty by default, no calculation.
  - The only check is « a number of days »; « -1 » or text is refused with a sentence.
  - It can also be filled on a contract in force, because it is information, not a term of the contract.
- **The termination dialog** shows it pre-filled from the contract and editable for that exit. The value of that exit is kept on the ended contract.
- **The end-of-service paper** prints the line only when the field is filled. When it is empty there is no line at all: no dash, no zero, no label.

Nothing else changed: no new screen, no new menu entry.

**Proof**, on a sandbox with demo names, through the same code the print button uses:

| | French | Arabic |
|---|---|---|
| Notice 30 days (SLIMANI) | `img/notice-1-paper-fr-30-days.png`: « Préavis (jours) : 30 » under « Date de sortie » | `img/notice-2-paper-ar-30-days.png`: « مهلة الإشعار (أيام) : 30 » |
| Field empty (BENALI) | `img/notice-3-paper-fr-empty.png`: no line | `img/notice-4-paper-ar-empty.png`: no line |

- The dialog: `img/notice-5-termination-dialog-prefilled.png` (30 pre-filled) and `img/notice-6-termination-dialog-empty.png`.
- The dialog was made taller so « Motif » is no longer cut off.
- Tests: 4 new.

## Step 2: the report's first label

- The label is now « Accordé ce mois — avances et prêts » / « الممنوح هذا الشهر — سلف وأقساط », on screen, in print and in the Excel export.
- Nothing else in the report changed.

## Step 3: the way back (tested)

**The installer refuses to go back.**
- Installing 1.48.0 or 1.45.2 over 1.50.0 stops with « Une version plus récente d'OptiPaie PRO est déjà installée ».
- It has done so since before 1.45.
- The customer must uninstall 1.50.0 first. Uninstalling keeps `%AppData%\OptiPaie DZ`.

**The database side**, on copies: a 1.48.0 database and a 1.45.2 database, each upgraded by 1.50.0, then given one more month of payslips made in 1.50.0.

| | From 1.48.0 | From 1.45.2 |
|---|---|---|
| Upgrade by 1.50.0 | step 47 → 50, backup `pre-migration-v47-…` | step 45 → 50, backup `pre-migration-v45-…` |
| (A) Old program opens the upgraded file as it is | yes, money identical | yes, money identical |
| (B) Old program, backup restored with its own « Restaurer une sauvegarde » | accepted; step 47; 36 payslips; 120 000 owed; **0 differences** with before the upgrade | accepted; step 45; same; **0 differences** |
| What (B) loses | the 12 payslips made in 1.50.0 after the upgrade | the same |

**Way (A) is a trap.** The old program does not keep 1.50.0's loan record.
- I went back without restoring, let the old program run December, then installed 1.50.0 again.
- 1.50.0 then showed **30 000 DA more owed than was true**:
  - AMRANI 90 000 instead of 80 000;
  - MEZIANE marked « Soldé » with 10 000 still owed;
  - SAADI 20 000 instead of 10 000.
- It would have withheld those instalments a second time.

**What a customer does to go back** (way B, the only safe one):
1. Know first that everything entered since the update must be entered again.
2. Windows → Paramètres → Applications → OptiPaie PRO → Désinstaller. The data stays.
3. Install the old `OptiPaie PRO Setup.exe`.
4. Open OptiPaie → Paramètres → « Restaurer une sauvegarde ». Choose `%AppData%\OptiPaie DZ\Backups\pre-migration-v<n>-<date>.db` (owner account).
5. Close and reopen OptiPaie.
6. Never keep working on the old program without step 4.

**What we must add so going back is safe** (not built):
1. **Repair on return.** When the new program opens a file, it adds to the loan record any repayment that has none. This is the 0048 take-over made repeatable, and it removes the trap even if a customer skips the restore.
2. **Record the last program version that wrote the file,** so the repair knows when to run.
3. **A restore list in Paramètres** showing the `pre-migration-…` backups by date and version.
4. **A downgrade path:** either a documented uninstall-then-install, or an installer that allows a downgrade.

## Step 4: the orphaned loan

**How the loan survived.**
- On **22 July 2026 at 17:45:51**, the trial's demo reset of that time ran: commit `bba2f96`, `DemoDataSeeder.EnsureDemo`, removed in 1.33.0.
- It found no demo company and « hid » every existing company and employee by deleting only the company row (« OptiraSoft ») and the employee row (« MOHAMED »).
- What stayed live:
  - his 1 000 DA loan;
  - his June payslip (net 0,00);
  - 4 attendance days;
  - 2 work certificates.

**Could it still happen? Yes, until this rebuild.** The only guard refused an employee *with payslips*. An employee with an advance not yet withheld, or with leave, attendance, equipment or documents, could still be deleted and leave those rows behind:

| Table | Could be left behind | Now |
|---|---|---|
| Loans (advances and loans) | yes | deletion refused; old orphans retired, with an audit line each |
| LeaveRequests, LeaveOpeningBalances | yes | refused; retired |
| AttendanceRecords | yes | refused; retired |
| AssetAssignments | yes, and the asset stayed « attribué » | refused; old ones returned, the asset becomes available again (audit line) |
| WorkCertificates, Evaluations, BehaviorLogs, TrainingParticipants | yes | refused; retired |
| EmploymentContracts | a signed contract: yes | refused; retired. A draft contract now goes with the employee |
| EmployeeElements | yes | deactivated |
| Payslips, PayrollRuns, the loan record | they stay with their deleted company | **never touched:** payroll and CNAS history, and the 22-payslip hash |

**Decision: clean up, and prevent; do not show them in totals.**
- An orphan belongs to someone you deliberately deleted, so nobody can open it to act on it.
- A total containing it shows money nobody can collect or explain.
- Retiring the rows marks them deleted; it never erases them. It makes the tables say what the screens say.
- The guard means no new orphan can appear. An employee with history keeps his record, and the program says to set his exit date.

**On a copy of your database:**
- the tables go from 4 loans / 96 000 to **3 / 95 000**, equal to the screen;
- the deleted employee's attendance, leave, equipment and certificates are retired;
- his one payslip stays as it is.

The demo removal (« Supprimer les données de démonstration ») uses its own whole-company deletion and is unaffected.

Tests: 3 new.

## Step 5: the guide in Darija

- `C:\Users\PC\Desktop\OptiPaie PRO\docs\release-1.50.0\GUIDE-SLF-DARIJA.md`
- Same ten steps, same images, buttons named exactly as on screen.
- Written with the Darija skill and checked with its checker; one word was fixed.

## Step 6: the exposed licence keys (stopped before voiding)

**What is exposed:** 34 key-shaped strings, in tracked files and in every pushed commit (the same 34 in both):
- **30 real keys** from `backend/admin/register-batch-30.sql`, also in `licenses-batch-30.pdf`;
- 2 examples: `PAY-8X2Q…` and `PAY-3M7H…`;
- 1 test fixture;
- 1 format placeholder.

**Printed cards.** I found five candidate files:

| File | Keys |
|---|---|
| `Desktop\optipaie-licenses.pdf` | 10 |
| `Desktop\optipaie-licenses 50.pdf` | 50 |
| `Desktop\optipaie-licensess.pdf` | 50 (identical to `OptiraRH-cartes-50-pages.pdf`) |
| `Downloads\optipaie-licenses.pdf` | 50 |

**None of the 34 exposed keys is on any of them.** The three 50-key sets differ from each other, so I cannot tell which one was printed. It does not change the answer for the exposed keys.

**Activations: not checked.**
- Only the admin console can read them.
- I do not use your admin login or refresh token, so the activation column is empty.
- Under your rule, nothing was voided, minted or reissued.

**Your device's key:** not found in any tracked file, any pushed commit or the screenshots, where it is masked.

**The table** (34 rows, full keys) is outside the public repository: `C:\Users\PC\AppData\Local\Temp\claude\1c0ce47d44173886\41f83509-89aa-418a-93d7-98a06fa73bb7\scratchpad\keys\exposed-keys-table.md`.

**To finish it, one of these:**
- Export the licence list with activations from the admin app and give me the file path. I then fill the activation column, list exactly which keys to void, and prepare the replacement list.
- Or void the keys with **0 activations** in the admin app yourself, then mint the replacements.

## Step 7: final binaries and the publish package

| Check (on `eae8511`) | Result |
|---|---|
| Test suite | **2 047 passed, 0 failed** (2 040 + 7 new). UI: 29 passed, 0 failed, 1 skipped (same machine-dependent test) |
| Clean build | **0 errors; 5 warnings, 5 distinct** (2 × DX1000, 2 × CS0108, 1 × Fody). Same as before: **0 new** |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`; both result files byte-identical to the reference |
| Nine upgrade paths 1.44.0 → 1.48.0 | all reach step 50 with a backup taken; loans, payslips and leave **0 differences**; net totals equal (1 401 296,85 up to 1.45.0, 1 401 313,92 from 1.45.1); owed 120 000 = 120 000 (`migration-paths-1.50.0.json`) |
| Interrupted upgrade (1.45.2 database) | ten kills; the file always intact; reopening finished at step 50 with 0 money differences. One kill hit the backup copy itself; reopening took a new complete backup |
| Money balance while money is owed (end of November) | 225 000 = 183 004 + 41 996, difference 0,00; payslip lines 153 004 = recorded 153 004 (`invariant-1.50.0-final-binaries.txt`) |
| Same month on two copies (November, 1.48.0 vs 1.50.0) | 20 payslips each; **1 difference:** BOUZID, whose November instalment had been paid in cash. 1.48.0 withheld it again (20 000) and recorded nothing; 1.50.0 does not. The 20 000 between the totals (766 395,39 vs 786 395,39) is exactly that line |

**The package (not published)**
1. **Installer:** `C:\Users\PC\Desktop\OptiPaie PRO\installer\output\OptiPaie PRO Setup.exe`, **159 124 436 bytes**, 1.50.0.0, built from `eae8511`. Also `OptiPaie PRO Update.exe` (37 834 339 bytes), which is the file `version.json` points to.
2. **`version.json`, ready to paste:** `docs/release-1.50.0/version.json.ready`. Its notes cover 1.49.0 and 1.50.0, because customers go from 1.48.0 straight to 1.50.0.
3. **WhatsApp announcement in Darija:** `docs/release-1.50.0/ANNONCE-WHATSAPP-DARIJA.md`. No version number, no technical word.
4. **Checklist:** `docs/release-1.50.0/CHECKLIST-PUBLICATION.md`.

**Important:** pushing `main` *is* publishing. The release workflow builds, releases and rewrites `version.json` by itself, so the installer the customers get is the one GitHub builds from the same commit.

## Step 8: the real install

Waiting for you; see the instructions in the reply. The result will be added here after the install.
