# OptiPaie PRO 1.59.0: the advance linked to the payslip, the working week per employee

Local commit only. Not published.

## 1. Advance ↔ payslip

What changed:
- Each row of « Prêts et avances » now shows « échéance 2 sur 3 · 5 000,00 », « sera retenu sur la paie de janvier 2027 » and « Reste dû ».
- A row button « Calculer sa paie » opens that employee's worksheet for that month, with the instalment inside. The status line says whether it is in.
- The advance line of the worksheet is a link (« échéance n sur N · voir l'avance › ») to the advance's window. That window shows the whole schedule month by month: Retenu sur la paie / Payé à la main / Reporté / À venir, with the balance after each month.
- The employee card lists his advances: the next month that takes an instalment, the schedule, and « voir l'avance › ».

Proof (demo data copy, clicked through the screens, not seeded):
- Advance for BRAHIMI Toufik: 15 000 DA in 3 × 5 000 from December 2026, entered through the form.
- The row showed « échéance 1 sur 3 · sera retenu sur la paie de décembre 2026 ». « Calculer sa paie » opened December with the advance in it:
  - base 40 000
  - advance 5 000
  - CNAS 3 600
  - IRG 2 272
  - net 29 128 DA
- After saving December:
  - The row shows « échéance 2 sur 3 · janvier 2027 », and the button opens January with « échéance 2 sur 3 ».
  - The advance shows December « Retenu sur la paie », repaid 5 000, still owed 10 000.

Screens: `img/p1-01` … `img/p1-06`, `img/p4-01`.

## 2. Working week per employee

What changed:
- « Semaines de travail » on the attendance screen. Tick several employees, tick their days, and one click saves them all in one transaction (audited). A week equal to the company's is stored as "like the company".
- A plain absence on an employee's own rest day (or a holiday) is not an absence:
  - it is not deducted;
  - it is not counted in the review;
  - it is printed as rest on the sheet.
  
  Leave is not affected.
- Today's list puts rest-day employees at the bottom with a « Repos » pill and the hours button. Work on a rest day is paid as rest-day overtime, as before.

Proof:
- `WorkWeekPerEmployeeTests` (3 tests) uses 30 employees, 10 of whom get Saturday in one call.
- Every Saturday marked absent for all 30: the 20 lose nothing, and the 10 are deducted.
- In a real month:
  - full net 34 128,00;
  - the one of the 10 who missed Saturday the 17th: 33 125,45;
  - the one of the 20 who came in on Saturday the 24th for 8 h: 36 715,21 (rest line 8 × 461,54 = 3 692,32).
- The review report counts 0 absences for everyone except the one who missed. Batch run: 30 succeeded.
- On screen, 10 were ticked with Saturday and saved in one click (« 31 · 21 comme l'entreprise · 10 avec leur semaine »). On Saturday 5 December: 10 present, 21 « En repos ».

Screens: `img/p2-01` … `img/p2-03`.

## 3. Online users

- When the licence does not have the online option yet, switching someone on now asks one plain question (« … pas encore activée ici. Avez-vous reçu une clé ? ») before the key box, instead of an error.
- The users window updates by itself when a PC joins, is approved or leaves.
- Proved end to end on two sandbox copies against the real server: key accepted, code produced, second PC joined and approved, office sees it connected. The details stay outside this public repository.

## 4. Other fixes found while using the screens

1. « Mois courant » on the attendance screen went to today; it now says « Aujourd'hui ».
2. The work-calendar button was hard-coded « Calendrier de travail · تقويم العمل »; it is now one language at a time.
3. The worksheet's save status mixed French and Arabic in one line, and its dialog was French only.
4. Batch payroll result counts were French only.
5. The advance window said « Détail du prêt » for an advance.
6. The work-week button was hidden in the collapsed month section; it is now in the header.
7. The printed attendance sheet showed « A » on an employee's own rest day.
8. The advance schedule's cells were not vertically centred.
9. The welcome and sign-in screens' update check was Arabic only, even on the French screen. Settings' answer was French only.
10. The licence state in Settings was French only and showed a technical server code.
11. Message boxes said « Confirmation », « Erreur » or the old name « OptiPaie DZ » in both languages, and Arabic text was aligned left. They now say « OptiPaie PRO » and read right to left in Arabic.
12. The French date was « Samedi 5 Décembre 2026 »; it is now « Samedi 5 décembre 2026 ».
13. The online switch in the users list had no accessible name.
14. The employee card's loan line ended with a bare « 2 × », which said the same thing as « échéance 2 sur 3 » less clearly. It was removed.

Not fixed (named):
- Yes / No on message boxes follow the Windows language. Changing that needs our own dialog everywhere.
- The rest of the licence card in Settings, and a few other old messages, are still French only.
- The join screen of a new PC is bilingual, because no language has been chosen yet. This is acceptable.

## 5. Release checks (on the final MSI, `OptiPaie PRO.msi` 23 674 880 bytes)

- Clean build of the whole solution: 0 errors, the same 5 old warnings (DevExpress ×2, CS0108 ×2, Fody), 0 new. The installer's Release build had 0 warnings.
- Nine upgrade paths (1.44.0 → 1.48.0 databases): all ok, schema 52, 36 payslips each, loan totals unchanged.
- The same month on two copies: identical, and identical to 1.54 / 1.55 (18 succeeded, 2 skipped, 0 failed; brut 1 066 000,00, net 820 215,71).
- Money balance: same as before (GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0,00).
- 22 reference payslips: `recompute-159final.txt` fingerprint a350e98843f82777…, unchanged.
