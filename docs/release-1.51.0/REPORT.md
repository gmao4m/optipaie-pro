# OptiPaie PRO 1.51.0: the rollback guard (not published)

**Not done yet:**
- Step 2, the check of your real install: waiting for you to open OptiPaie and write « fait ».
- Step 4, the exposed licence keys: waiting for the activation export.

Everything else is done.

**Code:** local commit `41ba8b3`; the program reports `1.51.0+41ba8b3`. Nothing pushed, nothing published, `version.json` untouched.

## The trap, and what closes it

**The trap.** A customer went back to an older program without restoring the backup, ran a month, then came back. The older program writes only the repayment rows, never the loan record that 1.49+ keeps. Back on the new version:
- the balance was too high;
- the instalment was taken a second time.

**What 1.51.0 does:**
1. **It records the version.** The file remembers the last program version that opened it, and the highest one.
2. **It never computes a month on a stale record.** Every month calculation (the plan, the month run, the Paie screen), and the month run itself before anything else, first compares the loan record with what the payslips left. It adds only what is missing:
   - a loan the old program created;
   - an amount it changed;
   - a payslip deduction or its cancellation;
   - a cash repayment or its removal;
   - a cancelled loan.
   It also counts what an old program took from a payslip made after the upgrade without recording it. That is counted for the employee and the month, so it is never counted twice.
3. **It does this by itself.** At opening it says one sentence (`img/guard-message-at-opening.png`):
   « Des paies ont été faites avec une ancienne version du programme. Les prêts et avances ont été remis à jour à partir de ces bulletins : rien ne sera retenu deux fois. » / « صُنعت بعض الأجور بنسخة قديمة من البرنامج. أُعيد ضبط القروض والتسبيقات انطلاقًا من هذه الكشوف: لن يُقتطع أيّ شيء مرّتين. »
   Opening the program a second time shows nothing.
4. **Paramètres** lists « Sauvegardes prises avant chaque mise à jour », each with « Restaurer ».
   - It was tested in the sandbox: the confirmation names the date and warns that what was entered since will be lost, and the file went back to its pre-update state.
   - That screen is not photographed here, per your rule.

**No false alarm.** On all nine upgraded version databases and on a copy of your own database, the repair finds **0** things to add. It also finds 0 in every loan test (now checked at the end of each). A customer who never went back sees nothing.

## The end-to-end proof, on the final files

Each run, in order:
1. The old version makes September and October.
2. 1.51.0 upgrades the file and takes a backup.
3. The old version again, without restoring: it records SAADI's November cash repayment and runs November.
4. 1.51.0 opens again.
5. 1.51.0 runs December.

| | From 1.48.0 | From 1.45.2 |
|---|---|---|
| What the old program itself shows | 120 000 owed | 120 000 owed |
| **The truth** (money actually taken: payslip lines + cash) | **110 000** | **110 000** |
| 1.51.0 before the repair (= what 1.50.0 would show) | 197 500 | 197 500 |
| **1.51.0 after the repair** | **110 000, equal to the truth for every loan** | **110 000, every loan** |
| December: withheld | AMRANI 10 000, MEZIANE 10 000, SAADI 10 000 (one instalment each) | same |
| Payslip lines = loan record | 205 000 = 205 000, 0 problems | same |

**The old program's own figure (120 000) is not the truth.** In November, 1.48.0 and 1.45.2 took SAADI's instalment from his payslip although he had paid it in cash, and recorded nothing. That is their old double-charge bug. 1.51.0 counts what was really taken, so SAADI ends at 0 after December and is never charged again.

**The month run also repairs by itself.** Run directly, without the opening step, it gave the same December and the same true balances.

Files: `rollback-proof-from-1.48.0.txt`, `rollback-proof-from-1.45.2.txt`.

## Checks on the final files (`41ba8b3`)

| Check | Result |
|---|---|
| Test suite | **2 049 passed, 0 failed** (2 047 + 2 new). UI: 29 passed, 0 failed, 1 skipped (same machine-dependent test) |
| Clean build | **0 errors; 5 warnings, 5 distinct** (2 × DX1000, 2 × CS0108, 1 × Fody). Same as before: **0 new** |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`; both result files byte-identical to the reference |
| Nine upgrade paths 1.44.0 → 1.48.0 | all reach step 50 with a backup taken; loans, payslips and leave **0 differences**; owed 120 000 = 120 000 (`migration-paths-1.51.0.json`) |
| Interrupted upgrade (1.48.0 database) | ten kills; the file always intact; reopening finished with 0 money differences |
| Money balance while money is owed (end of November) | 225 000 = 183 004 + 41 996, difference 0,00 (`invariant-1.51.0-final-binaries.txt`) |
| Same month on two copies (1.48.0 vs 1.51.0) | 20 payslips each; **1 difference:** BOUZID, whose November instalment had been paid in cash. 1.48.0 withheld it again; 1.51.0 does not. The 20 000 between the totals is exactly that |

**Installer:** `C:\Users\PC\Desktop\OptiPaie PRO\installer\output\OptiPaie PRO Setup.exe`, **159 131 608 bytes**, version 1.51.0.0, built from `41ba8b3`.

## The licence export: one sentence

In Supabase → SQL Editor, run:

```sql
select l.license_key, count(d.id) filter (where d.is_active) as activations
from licenses l
left join devices d on d.license_id = l.id
group by l.license_key
```

Then download the result as CSV to `C:\Users\PC\Downloads\activations.csv`.
