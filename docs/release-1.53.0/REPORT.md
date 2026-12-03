# OptiPaie PRO 1.53.0: the islands are connected, the first day is easy (not published)

**Importing 50 employees takes about 1 second of program time (0.75 s measured) and 5 clicks:** Importer, the file, Ouvrir, Importer, OK.

- In 1.52.0, importing **one** employee took 33 s, so 50 would have taken about 25 minutes (extrapolated). A single bad row also refused the whole file.
- The clicks are counted on the screen, not performed: your rule forbids mouse and keyboard. Everything else was measured through the services those screens call, on copies.

## The wiring table, re-run on the final files

| Section | 1.52.0 | 1.53.0 | Where it arrives now (measured) |
|---|---|---|---|
| Matériel | HALF | **FULLY** | Profile: 2 items, 115 000 DA, since when. Exit: the same list before confirming. End-of-service paper: settlement 40 000, phone ticked 30 000, **10 000 to pay**; nothing ticked = nothing taken. Report: 2 items late, 115 000 DA. Main screen: 1 person |
| Formation | HALF | **FULLY** | Profile: what, when, by whom, cost, expiry. Main screen: expires within 30 days. Reports: expiry, yearly cost per employee and company (100 000 = 50 000 + 50 000). Attestation FR + AR |
| Évaluation | ISLAND | **FULLY** | Profile: date, score, author. Sheet FR + AR with two signatures. A typed prime of 7 500 reaches the payslip: October gross 40 000 → **47 500**, November back to 40 000. Report: 1 done, 3 not done |
| Registre du personnel | did not exist | **NEW** | Reports: hiring order, printable FR or AR, exportable |

Full output: `wiring-1.53.0.txt`.

## What was fixed

**1. Import (PART 1).** Proof file: `personnel-client-50.xlsx`, 52 rows with a customer's own column names.
- **Preview, nothing written:** 44 new, 2 repeated, 6 to fix, each with its row and reason. Unknown columns are named and ignored.
- **Import:** 44 employees, 44 active contracts, 9 opening leave balances.
- **Same file again:** 0 created, 46 recognised (by NSS, then by name + hire date).
- **Month run:** 46 people paid, 0 blocked.
- The usual column names (Embauche, Salaire, N° SS, Fin CDD, Reliquat…) match by themselves. Changes you make are remembered.
- **Three older defects found by the proof and fixed:**
  - the audit journal waited 30 s per employee during an import, and the entry was then lost. Hiring from Recrutement had the same wait;
  - the warning naming a missing required column never appeared;
  - a column left out on purpose was matched again anyway.

**2. New employee in one step (PART 2).** Saving creates an active contract. A CDD without an end date is refused; the date is never filled in for you. Created, then paid: 45 000 gross, 37 593,50 net.

**3. Attestation de formation:** refused unless the result is « Réussi », because the paper states that the person followed the training.

**4. Employer CNAS rate (PART 7):** one source, default still 26 %. Every place with file and line is in `CNAS-RATE.md`. **The rate was not decided.**

## To confirm or know

- **Registre, « Qualification »** uses the employee's *Catégorie*. **« Motif de sortie »** is the reason typed when the contract was ended. Please confirm both with your accountant. No other column was invented.
- **One column « Nom et prénom » together is not split.** The file needs two columns; guessing would cut names like « BEN ALI ».
- **The employer CNAS rate has no field on the screens yet.** It is one value to change once the accountant answers.
- **Equipment deduction** is written on the end-of-service paper and in the journal. It is not a payslip line.
- **Menu:** no new entry. The new reports are in Rapports.

## Checks

| Check | Result |
|---|---|
| Test suite | **2 069 passed, 0 failed** (2 056 + 13 new). UI: 29 passed, 0 failed, 1 skipped (the same machine-dependent test) |
| Clean build | **0 errors; 5 warnings, the same 5** (2 × DX1000, 2 × CS0108, 1 × Fody). **0 new** |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, identical |
| Nine upgrade paths (1.44.0 → 1.48.0) | all reach step 51 with a backup; loans, payslips, leave **0 differences**; owed 120 000 = 120 000 |
| Copy of the file in use today (step 50) | upgraded to 51 with a backup, intact |
| Money balance, money still owed (end of November) | 225 000 = 183 004 + 41 996, difference 0,00 |
| Same month on two copies (1.52.0 vs 1.53.0) | 18 payslips each, **0 differences** (gross 1 066 000,00, net 820 215,71) |

**Installer:** `installer\output\OptiPaie PRO Setup.exe`, 1.53.0. **Nothing pushed, nothing published.**

**Your real file:** the OptiPaie program installed on this PC (1.50.0) was opened on 3 December at 02:54 and upgraded your real file from step 45 to 50, with its own backup. This work never opened it for writing; it was only copied. Counts are unchanged: 3 companies, 21 employees, 22 payslips.
