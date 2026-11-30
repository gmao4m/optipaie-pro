# One month as the HR manager — January 2026 — and everything the program prints

Customer-view audit of OptiPaie PRO (worktree build of 1.45.3). One month was lived on a **temporary database**, through the screens' own view-models (their commands and properties, as the buttons do). Where a button opens a modal box or a « Enregistrer sous » dialog, the harness called the same service or document class that the button calls. Every document produced was rendered to PNG and read.

- Harness: `tests/OptiPaie.UiTests/CustomerMonthAuditHarness.cs` (`[Explicit]`, in the audit worktree only, no change under `src/`)
- Raw log: `month-log.txt` (every number quoted below comes from it)
- Screenshots: `01-…` to `48-…`. PDF renders: `pdf-<document>-pN.png`. Close-ups: `zoom-*.png`

No message box opened during the run. The safety net that would have caught one recorded 0.

## Why January 2026

The program has a holiday calendar (Congés → Jours fériés). « Pré-remplir les fêtes civiles » adds five fixed dates: 1 Jan, 12 Jan (Yennayer), 1 May, 5 Jul and 1 Nov. The religious holidays are not included and must be typed by hand every year. The only month with **two** holidays in the program's own calendar is therefore **January** (Thu 1 and Mon 12 January).

2026 was used so the dates are real and in the past. The PC date during the run was 30/11/2026. Anything the program computes from "today" (contract alerts, dashboard period, "présents aujourd'hui") could not be moved to January, and this is noted wherever it matters.

## The company

The demo company « SARL Atlas Industrie » (20 employees) was seeded. One of them (REBAI, hired 01/10/2026) did not yet exist in January 2026. Nine employees were added through the « Nouvel employé » form, giving 29. The new hire on the 8th brings the total to **30**.

Company identifiers on file: NIF 000916025478931, NIS 000916025478931, RC 09/00-1245789 B 16, AI 16050124789, N° adhérent CNAS « 091-024-5789 ». The manager's name and the city are empty in the demo.

| Role in the story | Employee | Notes |
|---|---|---|
| Accountant's reference case | BELKACEMI Rachid, chauffeur, married, entered 12/05/2010, base 24 000 | added |
| Night guard | ZEROUAL Mokhtar, base 30 000 | added; follows the company week (Sun–Thu) |
| CDD ending on the 24th | HADJ Sofiane, base 32 000, CDD 25/07/2025 → 24/01/2026 | added |
| Leaves on the 28th (resignation) | SAIDI Nadia, comptable, base 52 000, since 01/02/2021 | added |
| Advance (acompte) 10 000 | BOUKHALFA Amine, base 35 000 | added |
| Loan 45 000 in 3 × 15 000 | LARBI Imane, base 42 000 | added |
| New hire on the 8th | TOUMI Walid, électricien, CDI, base 40 000 | hired 08/01/2026 |
| 4 days of annual leave (18–21/01) | BENALI Karim (demo), base 95 000 | |
| 3 days sick (13–15/01) | HAMADI Sofiane (demo), base 98 000 | |
| Unjustified absence 26/01, half day 27/01, late 06/01 | ZEROUAL Nadia, MEZIANE Yacine, BOUKHALFA (demo + added) | |

## Month log (what happened, day by day)

| Date | What the manager did, and on which screen | What the program did |
|---|---|---|
| Before the 1st | Pré-remplir les fêtes civiles 2026 (`03`) | Added 5 civil holidays, Arabic names only. The date box shows `2026/11/30` (a different format from the list) and the help text is partly hidden behind the year box. |
| Before the 1st | Nine employees added through « Nouvel employé » (`06`) | Each one gets a **draft** contract. The batch plan for January then showed **9 of 28 blocked: « Aucun contrat couvrant ce mois »** (`07`). Each draft had to be opened in Contrats and activated. For the CDD, the draft's end date defaulted to start + 1 year (25/07/2026) and had to be corrected to 24/01/2026 by hand (`08`). |
| Thu 01 | Présence du jour (`09`) | « Jour férié » banner and an empty list, so nobody can be entered. The guard's holiday work had to be painted « Repos travaillé » in the month matrix, which is collapsed under « Révision du mois ». |
| Sun 04 | Leave request for BENALI 18→21/01, then approval (`10`, `11`) | « 4 jour(s) décomptés · Payé (employeur) · solde 30 → 26 ». The approval wrote four « Congé » days into attendance. |
| Sun 04 → Wed 07 | Daily screen (`12`) | 29 rows, all « Présent » by default. That includes REBAI, who is not hired until October 2026. |
| Tue 06 | Clicked « R » for BOUKHALFA | Saved automatically. |
| Thu 08 | New hire TOUMI, draft contract completed and activated (`13`, `14`, `15`) | He appears in the batch plan. Nothing asks for the CNAS affiliation of the new hire. |
| Fri 09, Sat 10… | Daily screen | « Jour de repos — rien à saisir. » |
| Sun 11 | Acompte BOUKHALFA 10 000 and loan LARBI 45 000 / 15 000 (`16`, `17`, `18`) | Schedules « 1 mensualité » and « 3 mensualités — dernière : 15 000 ». |
| Mon 12 | Daily screen | Holiday banner, empty list. Guard painted « Repos travaillé » in the matrix. |
| Tue 13 | Sick leave HAMADI 13→15 as « Congé de maladie » (`19`, `20`) | « Payé (CNAS) · Non décompté ». It is written into attendance as « Congé » (the same letter C and colour as paid annual leave). |
| Fri 16 | Guard works the Friday | Not offered on the daily screen (`21`). Painted in the matrix. |
| Tue 20 | Looked for a warning about HADJ's CDD (`23`) | The alert window is « 30 days from the PC date », so it could not be shown for January in this run. 27 notifications are listed, almost all « Évaluation à finaliser ». |
| Sat 24 | HADJ's CDD ends | **Nothing happens.** The contract stays « En vigueur », the employee stays active, and a preview of his January pay says **31/31 days, 32 000 brut**. The manager ended the contract by hand (Contrats → Résilier, 24/01) (`24`). |
| Sun 25 → Thu 29 | Daily screen | HADJ is still listed after his contract ended. SAIDI is still listed on the 29th, after she left. |
| Mon 26 / Tue 27 | « A » for ZEROUAL Nadia, « ½ » for MEZIANE | Saved. |
| Wed 28 | SAIDI resigns: Contrats → Résilier, 28/01, « Démission » (`25`) | Exit date and inactive status are set. The program only offers an "assets to recover" box. It does not offer a certificat de travail, a solde de tout compte or a last payslip. |
| 31 / close | Matrix → Actualiser (`27`); Rapports présence (`28`); Traiter tout le mois (`29`–`31`); individual worksheet (`33`); Archive (`35`); CNAS (`36`, `37`); ATS (`38`); attestations (`39`–`41`); congés (`42`, `43`); prêts (`44`); dossier (`45`); rapports (`47`); tableau de bord (`48`) | See below. |

### What payroll did with each event (« Traiter tout le mois », 29 payslips, 0 skipped, 0 failed)

| Case | What should happen | What the program paid |
|---|---|---|
| TOUMI hired on the 8th | 24 of 31 days → about 30 967.74 base | **31 days, base 40 000**, net 34 128.00 |
| SAIDI left on the 28th | 28 of 31 days, plus the leave balance owed | **31 days, base 52 000**, net 42 243.60. No leave indemnity line. |
| HADJ, CDD ended on the 24th | 24 of 31 days | **31 days, base 32 000**, net 29 120.00 |
| Guard: 2 holidays + 1 Friday worked | Premium or compensatory rest | **30 000 flat, no line**. The work calendar has a « taux jour de repos/férié » setting (1 by default), but nothing in payroll reads it. |
| HAMADI, 3 days sick (shown as « Payé (CNAS) ») | Days handled per CNAS sick-pay rules (indemnités journalières) | **Full 98 000 by the employer**, no line and no mention. If CNAS also pays the days, they are paid twice. |
| BENALI, 4 days annual leave | Leave mentioned on the payslip | Full salary, nothing printed about the leave |
| ZEROUAL Nadia, 1 unjustified absence | Absence line « −2 903.23 » | Base silently reduced to **87 096.77**, with no absence line and no day count |
| MEZIANE, half day | −0.5 day | Base silently reduced to 90 516.13 |
| BOUKHALFA, acompte 10 000 | « Acompte » line | Printed as **« Remboursement prêt 10 000 »**, net 20 947.76. The catalog's own « Acompte » and « Avance » rubriques are not used. |
| LARBI, loan instalment 1/3 | Instalment, ideally with the remaining balance | « Remboursement prêt 15 000 », net 20 529.40. The ledger shows 30 000 remaining, but the payslip does not. |
| BELKACEMI, accountant's primes | IEP, IFSP, risque, zone, déplacement, salaire unique | The batch payslip held **base only (24 000, net 21 840)**. See the reference case below. |

Masse brute of the 29 batch payslips: **1 519 612.90 DA**. After the reference payslip was redone: **1 529 212.90 DA** (this figure is the DAC assiette).

## Friction log

Ordered from worst to least, for a real customer.

1. **Primes never repeat by themselves.** The WPF program has no place to attach a recurring element (IEP, panier, transport…) to an employee. The per-employee assignment exists only in the old WinForms project and the service. So « Traiter tout le mois » produces **base-salary-only** payslips for everyone. All 29 January batch payslips have one gain line. Every prime must be added by hand, employee by employee, on « Établir une paie », and again every month: the February worksheet for the driver reopened with **1 line**.
2. **Hire, exit and end of CDD are not prorated.** With the default calculation basis, a partial month is paid in full: TOUMI (hired on the 8th), SAIDI (left on the 28th) and HADJ (CDD ended on the 24th) all received 31/31 days. The review screen before issue says 31 « dus » and 31 « travaillés » for all three, so nothing warns the user.
3. **The daily attendance screen and the payroll check disagree.** The daily screen says « Tout le monde est présent par défaut — ne touchez que les exceptions ». The manager entered every working day that way. At month end the batch then flags **23 employees « À vérifier — Aucune présence saisie — mois complet supposé »**, and the review box shows in red: « 23 employé(s) sans pointage → mois complet payé » (`30`). The matrix KPI reads « Taux de présence **0,2 %** » (`27`), and the dashboard says « Présents aujourd'hui 0 — Aucune présence saisie aujourd'hui ».
4. **People who are not employed still appear as present.** The daily screen lists everyone, whatever their hire or exit date. The printed « Feuille de présence » marks REBAI (hired October 2026) present all January, TOUMI present on 4–7 January (before he was hired), HADJ present 25–29 and SAIDI present on the 29th (`pdf-attendance-sheet-p1`). In the matrix, by contrast, HADJ and SAIDI disappear for the **whole** month once their contracts are ended.
5. **A batch payslip cannot be completed.** On the worksheet, « Enregistrer » is refused: « Une paie existe déjà pour cet employé sur cette période ». « Archive → Corriger » only edits the lines already there and has no way to add a rubrique (`34`). The only path is Archive → Supprimer (confirmation and a written reason), then redo the payslip on the worksheet.
6. **Holiday work cannot be entered where people enter attendance.** On holidays and Fridays the daily screen shows a banner and no rows, even for the guard. « Repos travaillé » exists only in the matrix palette, which is collapsed by default. The daily legend does not list it.
7. **The end of a contract is silent.** On 24/01 the CDD stayed « En vigueur » and the employee stayed active. Ending it is a manual « Résilier ». When someone leaves, the program offers no certificat de travail, no solde de tout compte and no last payslip; it only shows the assets box.
8. **Solde de tout compte is hard to reach and incomplete.** The only button (« Reliquat ») is in Congés and needs one of the leaver's **leave requests** to be selected. SAIDI had none, so she cannot get one through the screen. Produced directly, it counts **2.5 days = 4 333.33 DA** (January 2026 only). Any unused balance from earlier years is ignored. In the same table, TOUMI (hired 8 days earlier) already shows **« Droit 30 »** for 2026.
9. **Nine new staff means nine contract round trips.** Each new employee gets a draft contract that blocks payroll until it is opened and activated in Contrats. The CDD draft also assumes one year.
10. **The CNAS employer number is accepted in one place and refused in two others.** « 091-024-5789 » is accepted by the company form and by « Contrôle de préparation » (« Tout est prêt pour la déclaration CNAS », `36`). The ATS refuses it (« 10 chiffres requis »), and generating the DAS file stops with « dépasse 10 caractères — l'export est refusé ». The user only finds out at the last step.
11. **The dashboard cannot look back.** The only choices are « Ce mois / trimestre / année », measured from the PC date. January cannot be shown once it is over. « Masse salariale (base) » shows **1 478 000 DA** (today's base salaries, REBAI included), against **1 529 212.90 DA** on the January payslips.
12. **Leave and sickness look the same.** The sick days print as « C », the letter and colour of « Congé payé », on the matrix and on the attendance sheet.
13. **Notifications are mostly noise.** 27 of them, nearly all performance evaluations. The one that matters (an expiring contract) is buried.
14. **Rubriques created by the user lose their method.** A new rubrique is always « quantité × prix », with no default and no Arabic label unless typed (`32`). Its position on the printed payslip comes from the catalog order, not the order it was entered: the reprint order differs from the first print.
15. **Number formats are mixed on screen.** The worksheet gain column shows `2,600.00` (English) next to totals `41 800,00 DA` (French) (`33`). The attendance recap PDF prints `30.5`.

## Reference payslip: our program against the accountant's

The case was built exactly as a customer would: four missing rubriques were created in « Gérer les rubriques », then six lines were added on « Établir une paie » with Base/Taux. On-screen totals: `33`. Archived print: `pdf-accountant-case-archived-fr-p1`.

| Line | Accountant (code · libellé · base · taux · gain · retenue) | Program, on screen | Program, printed payslip | Verdict |
|---|---|---|---|---|
| Code column | present | none | **no code column** | missing |
| Salaire de base | 24 000 · — · 24 000 | 24 000 | base 24 000, gain 24 000 | OK |
| Indemnité de zone (IFRI), non cot., non imp. | 200 · 13 · 2 600 | 200 × 13 = 2 600 | **base "2 600", taux empty**, gain 2 600 | amount OK, base/taux wrong |
| IEP 15 % | 24 000 · 15 % · 3 600 | 24 000 × 15 % = 3 600 | **base "3 600", taux empty**, gain 3 600 | amount OK, base/taux wrong; the rate is typed by hand (seniority is not used) |
| IFSP 10 % | 24 000 · 10 % · 2 400 | 2 400 | base "2 400", taux empty | amount OK, base/taux wrong; rubrique had to be created |
| Prime de risque/nuisance 15 % | 24 000 · 15 % · 3 600 | 3 600 | base "3 600", taux empty | amount OK, base/taux wrong |
| F-Déplacement, non cot., non imp. | 1 700 · 3 · 5 100 | 1 700 × 3 = 5 100 | base "5 100", taux empty | amount OK, base/taux wrong; rubrique had to be created |
| Salaire unique, non cot., non imp. | 500 | 500 | 500 | OK; rubrique had to be created |
| Salaire brut | 41 800 | 41 800,00 | 41 800,00 | **match** |
| Salaire cotisable | 33 600 | 33 600,00 | « Salaire soumis à cotisation » 33 600,00 | **match** |
| CNAS 9 % | 3 024 | 3 024,00 | « Retenue CNAS 33 600 · 9 % · 3 024,00 » | **match** |
| Base IRG | 30 576 | 30 576,00 | « Salaire imposable » 30 576,00 | **match** |
| IRG | 353,70 | 353,70 | « IRG 30 576 · barème · 353,70 » | **match** |
| Total retenues | 3 377,70 | 3 377,70 | 3 377,70 | **match** |
| Net à payer | 38 422,30 | 38 422,30 | 38 422,30 | **match** |
| Line order | cotisable gains, then non-cotisable | as entered | base, IFRI, IFSP, F-Dépl., SU, IEP, Risque (cotisable and non-cotisable mixed) | differs |

**Verdict:** every figure matches to the centime (brut, cotisable, CNAS, IRG base, IRG, retenues, net). The printed layout does not match what the accountant expects:

- there is no code column;
- on the archived and reprinted payslip, the Base column repeats the amount and Taux is empty for every prime, so « 24 000 × 15 % » appears as « 3 600 | — | 3 600 »;
- cotisable and non-cotisable lines are interleaved.

Getting there took four new rubriques, six manual lines, and deleting the batch payslip with a written reason. All of it must be redone next month.

## Everything printed — verdict per document

| Document (where in the program) | File | Verdict |
|---|---|---|
| Bulletins, combined PDF (Traiter tout le mois → Exporter tout) | `payslips-january-ALL-fr.pdf` (29 pages) | Readable, one page each. Only available inside the batch dialog right after the run; the Archive screen has no "export all". Content problems as below. |
| Bulletin FR (individual) | `payslip-*-fr.pdf`, `accountant-case-*-fr.pdf` | Totals correct. **Missing:** NIF/NIS/RC/AI (only the CNAS number is printed), period dates, worked days, absence/leave lines, loan balance or instalment number, payment mode, employee signature (only « Cachet et signature de l'employeur »). Catégorie prints « — ». A hand-correction is needed whenever a partial month, absence or sick leave is involved. |
| Bulletin AR | `payslip-toumi-ar.pdf`, `payslip-larbi-ar.pdf`, `accountant-case-archived-ar.pdf` | The heading, column titles, totals, period and employee block **stay in French**. Only the company name/address and catalog line labels switch to Arabic. **The company address prints « رقم 42 » although the address on file is « رقم 24 »** (`zoom-payslip-ar-address.png`). The digits are reversed. |
| Feuille de présence (Rapports) | `attendance-sheet.pdf` | One page in landscape, tidy. It **prints "P" for people not employed on those days** (REBAI all month, TOUMI before the 8th, HADJ after the 24th, SAIDI on the 29th). Holidays are blank with no « F ». Sick leave prints as « C ». No signature block. |
| Récapitulatif de présence | `attendance-recap.pdf` | TOUMI, SAIDI and HADJ show « 31 dus / 31 travaillés ». It prints « 30.5 » with a dot. Guard's holiday work is not shown. |
| Synthèse de présence (période) | `attendance-period.pdf` | Same figures as the récapitulatif. |
| DAC (CNAS → DAC → PDF) | `cnas-dac-2026-01.pdf` | Effectif 29, assiette 1 529 212.90, salariale 9 % 137 629.16, patronale 26 % 397 595.35, total 535 224.52. Movements list the entry of TOUMI and the exits of HADJ and SAIDI. **The branch breakdown on the same page adds up to 25.5 % (389 949.28 DA), not the 26 % headline.** The page itself labels the breakdown « à confirmer ». No NIF/NIS, no signature or stamp area. |
| DAS 2026 (CNAS → DAS) | none produced | « Contrôle de préparation » says everything is ready, but the file is **refused** because of the dashes in the employer number. DAS is only ever a text file for the portal; there is no printable DAS. |
| ATS (Attestations → ATS) | `ats-sick.pdf` | Values print over the CNAS form, and the employer and NSS boxes are filled correctly. The grid comes from payroll and shows only January 2026: « 31 jours travaillés » for an employee who was off sick 13–15. « Fait à » is empty, the date is the PC date (30/11/2026), and the signatory is blank. **The real screen refuses to generate it until the employer number is retyped without dashes.** |
| DRT (Attestations → DRT) | `drt-sick.pdf` | Stoppage 12/01, return 18/01 ticked, correct. « Fait à » is empty, the date is the PC date, and the signatory is blank. |
| Certificat de travail (Attestations RH) | `cert-travail-saidi.pdf`, `cert-travail-hadj.pdf` | Bilingual, with RC, NIF and CNAS. **The signature block « La Direction » falls alone on page 2.** « Fait à **Zone industrielle** » (the city is empty, so a piece of the address is used). The purpose is glued onto the sentence: « délivrée à l'intéressé(e) Fin de relation de travail. » It does not say « libre de tout engagement » and lists no positions held. Hand-correction likely. |
| Attestation de travail | `cert-attestation-toumi.pdf` | Same layout. |
| Attestation de salaire | `cert-salaire-belkacemi.pdf` | Shows **only the base salary, 24 000 DA**. The driver's real net is 38 422.30, and there is no brut, net or average of recent months, which banks ask for. The signature block again falls alone on page 2. |
| Décision de congé (Congés → Imprimer) | `leave-decision.pdf` | Correct data. **Arabic labels of two or more words come out in reversed word order** (e.g. « عدد الأيام » reads as « الأيام عدد »; `zoom-decision-arabic.png`). Dated by the approval timestamp. |
| Attestation de solde de congé | `leave-balance-certificate.pdf` | Same Arabic word-order problem. |
| Reliquat de congé / « solde de tout compte » | `leave-settlement-saidi.pdf` | Covers leave only (2.5 days, 4 333.33). The amounts print without thousands separators or DA (« 52000 », « 1733.33 »). It has the same Arabic word-order problem (`zoom-settlement-arabic.png`). It is not a solde de tout compte: there is no last salary, no prorata and no total due. |
| Soldes de congés (Congés → Soldes → PDF) | `leave-balances-2026.pdf` | Readable. TOUMI shows 30 days earned in January. |
| État des prêts et avances (Prêts → Rapport) | `loan-ledger-2026-01.pdf` | Figures correct (advance settled, loan 30 000 remaining). **The Arabic part of the title prints as empty boxes** (`zoom-loan-ledger-title.png`): this document does not use the Arabic font. |
| Contrat de travail (Contrats → PDF) | `contract-toumi.pdf` | Five short articles. **Missing:** the employer's NIF/RC and representative, the employee's birth date and address, work place, working hours, classification, and any reference to loi 90-11. « Fait le » has no place. A customer would rewrite it. |
| Dossier employé (Profil → PDF) | `dossier-saidi.pdf` | Clean one-page summary, marked « Sorti ». The presence block refers to the PC month (« novembre 2026 »). |
| Rapports (8, Rapports → PDF) | `report-*.pdf` | « Effectif (roster) » lists REBAI (hired October 2026) as part of January's staff. A row is cut across the page break (« Technicien de / maintenance »). The others (turnover, présence, passif de congés, prêts, formation, matériel, recrutement) print plainly. None is a payroll document. |

### Things a customer would print, then fix by hand before handing over

- Payslips of anyone hired, leaving, absent or sick during the month: the days and amounts are wrong or unexplained.
- Payslips with primes: the Base/Taux columns need rewriting, and the primes must be added by hand anyway.
- The advance printed as « Remboursement prêt ».
- The Arabic payslip's company address (24 printed as 42).
- Certificat de travail: « Fait à », the purpose sentence, the « libre de tout engagement » mention, and the signature on page 2.
- Attestation de salaire: brut and net must be added.
- ATS and DRT: « Fait à », the date and the signatory; ATS days worked for the stoppage month.
- The leave « reliquat », used as a solde de tout compte.
- The contract.

## What the program cannot print (customers will ask)

| Document | Status |
|---|---|
| Livre de paie / journal de paie (all payslips of a month in one table, with totals per rubrique) | **No.** There are only individual payslips and the combined PDF. |
| État des salaires / récapitulatif mensuel de paie (brut, CNAS, IRG and net per employee, with totals) | **No.** The DAC gives company totals only. |
| Ordre de virement / bank transfer list (RIB, net) | **No.** RIBs are stored but nothing produces a transfer list or file. |
| Registre du personnel (legal register: entries and exits, NSS, birth, nationality, qualification) | **No.** « Effectif (roster) » is a list of current staff and excludes leavers. |
| Solde de tout compte (last salary + prorata + leave indemnity + other sums due, signed) | **No.** Only the leave « reliquat ». |
| IRG declarations (G50 monthly, annual statement of wages / G29) | **No.** |
| DAS on paper | **No.** It is a portal text file only, and its export currently fails on this demo company. |
| Déclaration d'affiliation / entry declaration to CNAS for a new hire | **No.** The entry appears only in the DAC movements list. |
| Attestation de salaire with brut, net and the average of the last months | **No.** The base salary only. |
| Payslip with a code column and real base/taux for primes | **No.** See the comparison above. |

## Dashboard (as the screen shows it on 30/11/2026)

The screen cannot show January (period = this month / quarter / year from the PC date).

- Masse salariale (base): **1 478 000 DA**. Trend « ▲ 2,6 % sur 6 mois », min–max 1 440 000 – 1 478 000. This is built from base salaries, not from payslips.
- Effectif: **28**. Présents aujourd'hui: **0** (« Aucune présence saisie aujourd'hui »). À traiter: **2** (two demo leave requests). Échéances: **1** (HADDAD, contract ends 20/12/2026).
- Salaire moyen: **52 786 DA**. Contrats actifs: **28**. Encours prêts: **170 000 DA** (includes the demo loans). Départements: Production 14, Administration 5, Commercial 5, Informatique 4.

The same service, asked directly for January 2026 (not reachable from the screen): headcount 28 (start 28, end 27), entries 1, exits 2, turnover 7.3 %, average age 36.1. Masse salariale is still 1 478 000, against **1 529 212.90** actually paid in January.

## Side notes and limits of this run

- The run used a local trial on the temporary database so that every module was on, as for a customer. Before the trial started, the same batch **ran anyway but silently ignored attendance and loans**: the absent employee was paid in full and no loan was deducted. If a licence lapses, payslips come out wrong instead of being blocked.
- Alerts relative to "today" (contracts expiring within 30 days, dashboard period, "présents aujourd'hui") use the PC clock and could not be moved to January. In the code, a contract ending on 24/01 would appear in « Échéances » from 25/12. After the 24th, it stays « En vigueur » until someone ends it.
- Departments of the added staff were left at the first proposed value (« Production »).
