# OptiPaie PRO seen by a customer: what an Algerian HR manager meets in one month

**Date:** 30 November 2026. **Version studied:** 1.45.3, the installed build that customers have.

## How this study was done

Four pieces of work feed this report.

**1. I used the real program myself, with the mouse path a customer takes.**
- **The copy:** the installed 1.45.3 was copied into a separate folder, with its own data folder.
- **No outside contact:** its licence and update addresses were blanked.
- **Live data untouched:** your live database was never opened by the program.
- **The data:** the program's own demo company, « SARL Atlas Industrie », with 30 employees.
- **What I timed:** I counted the clicks for the 10 daily tasks and captured every screen.
- **Files:** [_work/gui-walkthrough.md](_work/gui-walkthrough.md); screenshots in [screens/](screens/).

**2. A full month lived on a temporary database:** January 2026, with 30 employees.
- **The month included:**
  - a hire on the 8th;
  - leave, sick leave and an absence;
  - a night guard working a Friday and two holidays;
  - an advance and a 3-instalment loan;
  - a CDD ending on the 24th and a resignation on the 28th;
  - then the month close, with every document printed and read page by page.
- **Files:** [_work/month/month-and-printing.md](_work/month/month-and-printing.md), with 48 screenshots and every PDF in [_work/month/](_work/month/).

**3. Leave, attendance and overtime tested case by case, with real numbers.** File: [_work/leave-attendance-overtime.md](_work/leave-attendance-overtime.md).

**4. Every section, plus the Algerian reality checklist,** run through the program's real services. File: [_work/sections-and-reality-check.md](_work/sections-and-reality-check.md).

**Competitors** were researched from their public pages: [_work/competitors.md](_work/competitors.md).

**Rules kept:**
- Nothing in the program was changed.
- Every test ran on a copy or a temporary database with demo data.
- The test files that were written stay in separate working folders, outside the product.

**Two things to know when reading:**
- **Licence state.** On a database with no licence and no trial started, the payroll still runs, but it silently ignores attendance and loans. All figures below are for a licensed customer.
- **Not checked against legal texts.** The legal points marked "to confirm" are common Algerian practice, and an accountant should confirm them.

---

## 1. One month as the HR manager

### What happened, in order

| When | What I did | What the program did |
|---|---|---|
| First start | Opened the program | Before any screen: create an owner account (4 fields), then tick « J'ai enregistré ce code » under a recovery code. The program takes about **12 seconds** to open. |
| Before the 1st | Added the holidays for 2026 | « Pré-remplir » adds 5 civil holidays only (1 and 12 Jan, 1 May, 5 Jul, 1 Nov). **Aïd, Mawlid, Achoura and Awal Muharram must be typed by hand every year.** |
| Before the 1st | Added 9 employees with « Nouvel employé » | Each gets a **draft** contract. The month's payroll plan then said **9 of 28 blocked: « Aucun contrat couvrant ce mois »**. Each draft had to be opened in Contrats and activated, one by one. The CDD's end date defaulted to one year and had to be corrected by hand. |
| Thu 1 (holiday) | Daily attendance | « Jour férié » and an empty list. The guard who works the holiday cannot be entered here; only in the month grid, which is folded away. |
| Sun 4 | Leave request, 4 days, then approval | « 4 jours décomptés · Payé (employeur) · solde 30 → 26 ». Approval writes the days into attendance by itself. |
| Every working day | Daily attendance | All rows show « Présent » by default, including **someone not hired until October** and, later, both leavers after they left. Only the exceptions were clicked. |
| Thu 8 | New hire, contract completed and activated | He appears in the payroll plan. Nothing asks for his CNAS affiliation. |
| Sun 11 | An advance of 10 000 DA and a loan of 45 000 DA in 3 × 15 000 | Both are entered on the same « Nouveau prêt » form. The advance later prints on the payslip as « **Remboursement prêt** ». |
| Tue 13 | Sick leave, 3 days | Marked « Payé (CNAS) · Non décompté ». It shows in attendance with the same letter **C** and the same colour as paid leave. |
| Fri 16 | The guard works his rest day | The daily screen says « Jour de repos — rien à saisir ». Only the folded month grid accepts it. |
| Sat 24 | The CDD ends | **Nothing happens.** The contract stays « En vigueur » and the employee stays active and paid for the full month until someone presses « Résilier » by hand. |
| Wed 28 | Resignation | Contrats → Résilier sets the exit date. The only thing offered is a box listing equipment to recover: **no work certificate, no solde de tout compte, no last payslip.** |
| Month close | Payroll for everyone: Paie → Traiter tout le mois → Lancer | Done in about 3 seconds. The review then shows in red: « **23 employé(s) sans pointage → mois complet payé** », although attendance was entered every day the way the screen asks. |

### What payroll paid

| Person | What should happen | What the program paid |
|---|---|---|
| Hired on the 8th (base 40 000) | 24 of 31 days, about 30 968 | **The full month, 40 000** |
| Left on the 28th (base 52 000) | 28 of 31 days, plus the leave owed | **The full month, 52 000**, no leave line |
| CDD ended on the 24th (base 32 000) | 24 of 31 days | **The full month, 32 000** |
| Night guard: Friday + 2 holidays worked | Premium or compensatory rest | **Flat 30 000, no line** |
| 3 days sick | CNAS daily-allowance rules | **Full salary paid by the employer**, nothing printed. If the CNAS also pays, the days are paid twice. |
| 4 days annual leave | Leave shown on the payslip | Full salary, nothing printed about the leave |
| 1 unjustified absence | An « Absence » line | The base salary silently becomes 87 096.77 instead of 90 000, with no line saying why |
| The driver with 6 primes (the accountant's case) | IEP, IFSP, risque, zone, déplacement, salaire unique | The month run gave him **base salary only, net 21 840**. See below. |

**The largest single problem of the month:** the program has no place to attach a prime to an employee once and have it come back every month. The month run produced **29 payslips with one line each (base salary).**
- **The work-around:** every prime is added by hand, employee by employee, on « Établir une paie ».
- **A run payslip cannot be completed.** « Enregistrer » is refused because « Une paie existe déjà ». The correction window cannot add a line. The only way is Archive → Supprimer, with a written reason, then redo the payslip.
- **Every month starts again:** the driver's February sheet reopened with 1 line.

### The accountant's reference payslip

All the figures match the accountant to the centime:
- brut **41 800**;
- cotisable **33 600**;
- CNAS **3 024**;
- base IRG **30 576**;
- IRG **353,70**;
- retenues **3 377,70**;
- net **38 422,30**.

Getting there took four new rubriques, six manual lines, and deleting the run payslip first. Section 6 shows how the printed version differs from the accountant's.

### The friction log, worst first

1. **Primes do not repeat.** See above.
2. **Partial months are paid in full:** a hire, an exit and the end of a CDD. The review screen says 31 « dus » and 31 « travaillés » for all three, so nothing warns you.
3. **The attendance screen and the payroll check contradict each other:**
   - The daily screen says « Tout le monde est présent par défaut — ne touchez que les exceptions », **but it saves nothing for those people.**
   - At month end, payroll flags everyone you did not touch.
   - The dashboard says « Présents aujourd'hui 0 ». The month grid says « Taux de présence 0,2 % ».
4. **People who are not employed show as present:** before their hire date and after their exit date, on screen and on the printed attendance sheet.
5. **A run payslip cannot be completed:** delete and redo.
6. **Holiday and rest-day work** can only be entered in the folded month grid, and it earns nothing.
7. **The end of a contract is silent.** Ending one offers no exit papers.
8. **The leave « reliquat » (the only exit calculation) is wrong and hard to reach:**
   - it needs one of the leaver's leave requests to be selected first, so a leaver who never took leave cannot get one from the screen;
   - computed directly, it ignores earlier years.
9. **Each new employee means a second trip to Contrats** to activate a draft contract. Until then, payroll **skips them silently**, and the only sign is a count of « Ignorés ».
   - In my own walk the single-employee « Paie » screen still let me compute and save a payslip for those same blocked people. The two payroll screens disagree.
10. **The CNAS employer number « 091-024-5789 »** (with dashes, as in the demo company):
    - accepted by the company form;
    - accepted by « Tout est prêt pour la déclaration CNAS »;
    - then **refused** by the ATS and by the DAS export, at the last step.
11. **The dashboard** cannot show a past month. Its « Masse salariale (base) » is today's base salaries, **1 478 000 DA**, against **1 529 212,90 DA** actually paid in January.
12. **Sick leave and paid leave look the same** in attendance (both « C »).
13. **27 notifications, nearly all « Évaluation à finaliser ».** The expiring-contract alert is buried among them.
14. **A new rubrique always opens as « quantité × prix»**, with no Arabic label unless typed. Its place on the printed payslip follows the catalogue, not the order you entered it.
15. **Mixed number formats** on one screen: `2,600.00` next to `41 800,00 DA`.

---

## 2. Clicks and seconds for the 10 tasks

**Method:**
- **A click** is any button, menu entry, list row or confirmation; a drop-down counts 2.
- **Seconds are estimated, not stopwatch times:** about 2 s per click, 0.3 s per typed character and 1 s to read a confirmation, plus the waits I measured (screens open in under 1 s, a 30-person payroll takes about 3 s).
- **The rule:** more than 3 clicks for a daily task is a defect.

| # | Task | Clicks | Time | Verdict |
|---|---|---|---|---|
| 1 | Today's attendance for 30 | **1** | ~3 s | Fast, but **nothing is saved**; month-end review then flags the untouched people. **Defect in logic, not in clicks.** |
| 2 | Approve one leave | **4** (Congés → ⋯ → Accepter → Oui) | ~9 s | **Defect.** « Accepter » sits in a 10-item menu. |
| 3 | Give an advance | **~12** + 2 amounts | ~30 s | **Defect.** An advance uses the loan form (employee, type, amount, instalment, first month and year). |
| 4 | Full monthly payroll | **3** | ~10 s | Fast, but 10 of 30 skipped silently in my walk (no active contract), and every payslip is base-only unless primes are re-typed. |
| 5 | Print one payslip | **4** (Archive → ⋯ → Imprimer → Imprimer) | ~10 s | Acceptable for a monthly task. |
| 6 | Print all payslips | **~8** + a file name | ~30 s | **No print-all.** You save one big PDF, then print it from another program. Only possible inside the run window; the Archive has no « export all ». |
| 7 | Attestation de travail | **~11** + the purpose | ~35 s | **Defect.** PDF only, no print button; then print from another program. |
| 8 | Monthly declarations | **4** for the DAC PDF | ~12 s + retyping | The program says itself « Récap à recopier sur le portail CNAS — saisie manuelle ». **There is no IRG/G50 at all.** |
| 9 | New employee, zero to ready-for-payroll | **~12** + ~40 characters | ~50 s | Two modules: Employés, then Contrats → ⋯ → Activer → Oui. Miss the second part and payroll skips the person without telling you. |
| 10 | Leave days left | **3** (Rapports → list → Passif de congés) | ~8 s | Correct for everyone (30 − 4 = 26). **But the Congés screen, filtered on an employee with no request, shows « Disponible 0 ».** The real figure is 30. |

**Defects by your rule:**
- **Daily tasks over 3 clicks:** 2, 3 and 7.
- **Monthly tasks that send you to another program or another module:** 1, 4, 6 and 9.

---

## 3. The 18 sections

**What each letter means:**
- **a** = what it does;
- **b** = what an Algerian company needs that it does not do;
- **c** = does it calculate;
- **d** = what it is connected to;
- **e** = reports;
- **f** = prints and whether they can be used as they are;
- **g** = what confuses a user on screen;
- **h** = score out of 10.

The full answers with every number are in the `_work` files. This is the short version.

| Section | a / b in one line | c | d | e / f | g (screen) | h |
|---|---|---|---|---|---|---|
| **Paie** | **Does:** the payslip for one employee or the whole month. **Missing:** primes that repeat, prorating at hire and exit, the payroll journal, IRG/G50, bank list. | Yes: brut, CNAS, IRG and net match the accountant | Attendance (absences only), loans, CNAS, ATS | **Reports:** payslip PDF only. **Print:** no code column; Base/Taux lost on reprint; no NIF/RC; no absence or leave lines | « Ignorés 10 » with no list on the main screen; the single-employee screen pays people the run refuses | **4** |
| **Pointage** | **Does:** daily list, month grid, times in and out. **Missing:** night shifts across midnight, more than one start time, bulk fill, time-clock import, religious holidays. | Absence deduction on the base only | Payroll (absences), leave | **Print:** attendance sheet, recap, period summary. The sheet marks non-employees « P » | « Present by default » saves nothing; holiday and rest-day work is hidden in the folded grid | **4** |
| **Congés** | **Does:** request → approval workflow, 12 types, 2.5 days/month. **Missing:** leave pay (1/12), carry-over, opening balance, southern days, earned-to-date. | Days, yes. Money, **never** | Attendance → payroll (unpaid leave only) | **Print:** decision, balance attestation, « reliquat ». Arabic word order reversed | Balance card shows 0 for an employee with no request; maternity and sick leave labelled « Payé (employeur) » | **4** |
| **Acomptes / prêts** | **Does:** loans with instalments taken in payroll, balance, late flag. **Missing:** a real advance (it is a loan), a debt acknowledgement, a link to the exit. | Yes: balance, instalments | Payroll | **Print:** loan register PDF; its Arabic title prints as empty boxes | The advance prints as « Remboursement prêt » | **5** |
| **Heures sup** | **Does:** counts hours above 8 a day. **Missing:** paying them; 50/75/100 % rates; night; holidays; compensatory rest. | **No money at all.** The 50 % setting and the rest-day rate are never read | None | **Reports:** none. **Print:** none | The « Heures supplémentaires » line prints **+0.00** even with hours and a rate | **1** |
| **Contrats** | **Does:** CDI/CDD records, expiry alert, renewal, termination. **Missing:** CDD reason, amendment, end-of-trial alert, exit letters, settlement. | Dates only | Employee record, equipment, recruitment | **Print:** 5-article contract, French only, no NIF/RC, no place; must be rewritten | A CDD that ends stays « En vigueur »; « Solde de tout compte » window only lists equipment | **4** |
| **Recrutement** | **Does:** openings, candidates, stages, « Embaucher » creates the employee. **Missing:** ANEM notice, offer letter. | Counts | Employees, contracts | **Reports:** recruitment funnel. **Print:** none of legal value | Opens on two empty panels with no first step shown | **5** |
| **Documents / attestations** | **Does:** work and salary attestations, certificat de travail, CNAS ATS/DRT on the pre-printed form. **Missing:** salary attestation with real pay, settlement receipt, work-accident form. | Seniority; ATS figures from payroll | Employee, company, payslips | **Print:** bilingual with RC/NIF. **Signature falls alone on page 2**; « Fait à Zone industrielle »; salary attestation shows base only | No print button, PDF only; ATS fields « Responsable » and « Lieu » not filled from the company record | **5** |
| **Déclarations** | **Does:** DAC recap to retype, DAS files for the portal, CACOBATPH. **Missing:** anything for IRG (G50, G29/301 bis), a payment slip. | CNAS, yes | Payslips, employees | **Print:** DAC worksheet with **two employer amounts** (26 % and 25.5 %, « à confirmer ») | « Tout est prêt » then the DAS is refused at the last step on the demo's own employer number | **3** |
| **Évaluation** | **Does:** weighted templates, campaigns, behaviour log, best employee. **Missing:** link to a productivity bonus, signed interview form. | Scores, averages, trends | Employee profile only | **Reports:** PDF/CSV exports. **Print:** internal only | Fills the notification list (27, almost all evaluations) | **5** |
| **Formation** | **Does:** sessions, participants, cost. **Missing:** training-tax check, annual plan, apprentices. | Totals | Profile, dashboard | **Reports:** one list | — | **3** |
| **Matériel** | **Does:** inventory, assignment, return, repair, warning at exit. **Missing:** a handover receipt to sign. | Totals | Contracts (exit warning), profile | **Reports:** inventory list | — | **5** |
| **Archive** | **Does:** reprint and correct any payslip, with history. **Missing:** annual totals per employee, the company's annual payroll book. | Recalculates on correction | Payroll, CNAS | **Print:** reprints only | A correction cannot add a line; the only way is delete and redo | **5** |
| **Tableau de bord / rapports** | **Does:** headcount, ages, turnover, breakdowns, 8 HR reports. **Missing:** **every money report**: journal, IRG, net list, employer cost, month-on-month. | Counts only. « Masse salariale » is today's base salaries, not payroll | Every module except the payslips | **Reports:** 8 HR lists (PDF/CSV) | « Présents aujourd'hui 0 » next to an attendance screen saying 30; cannot show a past month | **3** |
| **Employés** | **Does:** full record FR/AR, NSS, RIB, import/export Excel, 360° profile. **Missing:** a place for standing primes, nationality, an employee number you choose, the staff register. | Age, seniority | Everything reads it | **Print:** employee dossier (internal) | 33 fields; saving sends you to another module to activate the contract | **5** |
| **Sociétés** | **Does:** identifiers (NIF, NIS, RC, AI, CNAS), several companies kept apart. **Missing:** several sites under one company. | No | Everything is per company | — | Accepts an employer number format the DAS refuses | **6** |
| **Utilisateurs / rôles** | **Does:** 5 fixed roles, hashed passwords, activity journal. **Missing:** login on by default, adjustable rights, a payroll run in the journal. | No | Gates every screen | **Reports:** none | First start forces an owner account, yet « Utilisateurs » shows « 0 utilisateur(s) » with login unticked: two kinds of account | **5** |
| **Paramètres** | **Does:** language, IRG/CNAS switch, backup, licence, the catalogue and calendars. **Missing:** the customer cannot update SNMG, IRG scale or CNAS rates; the overtime rate and allowance ceilings can be typed but change nothing. | No | Payroll, leave, attendance | — | The licence « Client » row shows a code starting « PAY- » that looks like the licence key (it is not); the device ID shows in full | **4** |

**Average: 4.2 / 10.**
- **Highest:** Sociétés, at 6.
- **Lowest:** Heures sup at 1, then Déclarations, Formation and Tableau de bord at 3.

---

## 4. The leave section, case by case (base 50 000 DA)

| Case | What the program gives | What it should give |
|---|---|---|
| 1. Hired 15 March 2026: days on 31 December | **25 days**, computed automatically (22.5 with an optional art. 44 rule, off by default). But the same 25 show **in April**: 22 days were approved two weeks after hiring. | 25 at year end, about 2.5 in April |
| 2. 2.5 days per month | The default, changeable. **But the setting is shared by every company:** changing it for company B moved company A's employee from 30 to **39.96** days. | One setting per company |
| 3. Southern wilayas (+10 days) | **Not handled.** No zone field anywhere. | Extra days by wilaya |
| 4. Reliquat (unused days carried over) | **Lost.** 20 unused 2025 days vanish; a 37-day request is refused at 30. The exit payment is **22 500 DA** and ignores **30 000 DA** owed for 2025. There is no way to type an opening balance. | Carried over and paid at exit |
| 5. Congé de récupération | The type exists. Working a rest day earns nothing, and **20 days were granted to someone who never worked a rest day**, without a warning. | Credit earned by rest-day work, and a limit |
| 6. Sick leave, 3 days | By default the net is unchanged: **40 915,00**, the employer pays everything. With the « strict CNAS » option the net is **37 702,47** (3/31 deducted), but the option is not retroactive. A Thursday-to-Saturday certificate counts **1 day**. No CNAS allowance line. | Calendar days, the CNAS rule, a visible line |
| 7. Unpaid leave, 3 days | Net **37 702,47** (default), **37 593,50** (thirtieths), **36 130,00** (working days). The deduction is automatic, but only on the base; fixed primes stay whole. | Correct, with a visible « absence » line |
| 8. Does approval change the payslip? | **Yes, if the payslip is computed after approval.** A payslip already saved stays at **40 915,00** instead of 37 702,47, with no warning. The payslip never shows a leave line or a leave indemnity. | A warning when a saved payslip is affected, and a leave line |

**Why customers say "the leave section does not calculate":**
- It counts days, and it never pays a dinar of leave.
- It shows a full year's right in advance.
- It loses last year's days.
- The leave screen shows 0 for anyone who has not yet made a request.

**Leave score: 4 / 10.**

---

## 5. The Algerian reality checklist

| Item | Verdict | What happened |
|---|---|---|
| Solde de tout compte | **Not handled** | The exit date is ignored (full month paid). The leave payout is a separate PDF that ignores earlier years. No last salary + leave + loan balance in one paper, no receipt. |
| Registre du personnel | **Not handled** | Only a list of current staff; leavers drop off; no nationality or birth place. |
| Certificat de travail / attestation de salaire | **Partial** | Bilingual with RC/NIF, but the signature falls alone on page 2 and the salary attestation shows the base salary only. |
| CDD / CDI and trial period | **Partial** | Both stored; no CDD reason, no end-of-trial alert, no letters; a CDD that ends stays active. |
| Overtime, nights, holidays | **Not handled** | Hours are counted, never paid. The night guard's net was **34 128,00** with or without his Friday and two holidays. |
| Panier, transport, zone, ceilings | **Not handled** | Panier and transport are exempt from IRG at any amount; a ceiling typed in the catalogue changes nothing. No zone allowance. |
| Prime annuelle / 13th month | **Partial** | Can be created by hand; nothing calculates it. |
| Sick leave | **Partial** | Paid in full by the employer by default; no CNAS allowance line; working days instead of calendar days. |
| Accident de travail | **Partial** | No leave type and no declaration; ATS and DRT can be printed. |
| SNMG floor | **Partial** | A warning, then saving anyway is allowed. The customer cannot change the SNMG value. |
| Employer charges / true cost of an employee | **Not handled** | Calculated and stored on every payslip, shown nowhere per employee. |
| Correction / rappel (back pay) | **Partial** | Correcting a payslip works and updates the DAC. No back pay in a later month. |
| Partly paid in cash | **Not handled** | One payment method per employee, and it is never used or printed. |
| Several sites | **Not handled** | Only separate companies. |
| Religious holidays | **Not handled** | Typed by hand every year. |
| Southern wilayas' leave | **Not handled** | — |

### What an Algerian company does every month that this program cannot do

1. **Pay its staff from a list:** no bank-transfer list or file, no CCP list, no cash list. The RIBs are stored and never used.
2. **Print the livre de paie / journal de paie:** all employees, all lines, with totals.
3. **Total the IRG withheld and prepare the G50.** There is no IRG output of any kind.
4. **Pay overtime, night work and holiday work** without a calculator.
5. **Run the month with the usual primes already on the payslips.** Every prime is re-typed every month.
6. **Pay a new hire or a leaver for the days they actually worked.**
7. **File the DAC without retyping it,** and with one employer amount instead of two.
8. **See what each employee costs** (gross + employer charges).
9. **Give a leaver their solde de tout compte** with the last salary, the leave owed and the loan balance.
10. **Apply the allowance ceilings** for panier and transport.

---

## 6. Printing, compared with the accountant's payslip

### The payslip against the accountant's (code · libellé · base · taux · gain · retenue)

| Line | Accountant | Program, printed | Verdict |
|---|---|---|---|
| Code column | present | **none** | missing |
| Salaire de base | 24 000 | 24 000 | OK |
| Indemnité de zone | base 200 · taux 13 · gain 2 600 | base « 2 600 », taux empty, gain 2 600 | amount OK, base/taux wrong |
| IEP 15 % | 24 000 · 15 % · 3 600 | « 3 600 · — · 3 600 » | amount OK, base/taux wrong; the rate is typed by hand, seniority is not used |
| IFSP 10 % | 24 000 · 10 % · 2 400 | « 2 400 · — · 2 400 » | same; the rubrique had to be created |
| Prime de risque 15 % | 24 000 · 15 % · 3 600 | « 3 600 · — · 3 600 » | same |
| Frais de déplacement | 1 700 · 3 · 5 100 | « 5 100 · — · 5 100 » | same; the rubrique had to be created |
| Salaire unique | 500 | 500 | OK; the rubrique had to be created |
| Brut / cotisable / CNAS / base IRG / IRG / retenues / net | 41 800 / 33 600 / 3 024 / 30 576 / 353,70 / 3 377,70 / 38 422,30 | identical | **match to the centime** |
| Line order | contributory primes, then non-contributory | mixed | differs |

**Also missing from every payslip:**
- the company's NIF, NIS and RC (only the CNAS number is printed);
- days worked;
- absence and leave lines;
- the loan balance;
- the payment method;
- the employee's signature;
- year-to-date figures.

The « Catégorie » prints as « — ».

### Every document printed

| Document | Can it be handed out as it is? |
|---|---|
| **Payslip (French)** | Totals correct. Wrong or unexplained for anyone hired, leaving, absent or sick that month. An advance prints as « Remboursement prêt ». |
| **Payslip (Arabic)** | **No.** Headings, totals and the employee block stay in French. The company address prints « **رقم 42** » although the file says « رقم 24 »: the digits are reversed. |
| **All payslips in one PDF** | Readable. Only reachable from the run window, right after the run. |
| **Feuille de présence** | Tidy, but it prints « P » for people not employed on those days. Holidays are blank. Sick days print as « C ». No signature. |
| **Attendance recap / period summary** | The hire, the leaver and the ended CDD all show « 31 dus / 31 travaillés ». |
| **DAC** | **Two employer amounts on one page:** 26 % = 397 595,35, and the breakdown adds up to 25,5 % = 389 949,28, marked « à confirmer ». No NIF and no signature. |
| **DAS** | Not produced: refused because of the dashes in the employer number. There is no paper DAS. |
| **ATS** | Prints onto the CNAS form. However: « Fait à » is empty; it carries today's date; the signatory is blank; it lists **31 days worked** for someone sick 3 days. The screen refuses to generate it until the employer number is retyped without dashes. |
| **DRT** | Dates correct. « Fait à » empty, today's date, no signatory. |
| **Certificat de travail / attestation de travail** | **Fix by hand before handing out:** <br>• the signature « La Direction » falls alone on **page 2**;<br>• « Fait à **Zone industrielle** »;<br>• the purpose is glued onto the sentence;<br>• no « libre de tout engagement »;<br>• only the current job is listed. |
| **Attestation de salaire** | Shows the **base salary only** (24 000 instead of a net of 38 422,30). Signature on page 2. Banks will refuse it. |
| **Leave decision and leave-balance attestation** | Data correct. **Arabic labels of two or more words print in reversed order.** |
| **« Reliquat de congé (solde de tout compte) »** | Leave only. Amounts printed without separators or « DA » (« 52000 »). Arabic order reversed. **Not a solde de tout compte.** |
| **Loan register** | Figures correct. The Arabic title prints as **empty boxes**. |
| **Employment contract** | Five short articles, French only. Missing: NIF/RC, the employer's representative, the work place, working hours, any reference to loi 90-11, and « Fait à ». A customer would rewrite it. |
| **Employee dossier** | Readable, internal. |
| **8 reports** | Plain lists. A row is cut across the page break. **None of them is a payroll document.** |

**What the program cannot print at all:**
- livre de paie / journal de paie;
- état des salaires;
- ordre de virement;
- registre du personnel;
- solde de tout compte;
- G50;
- G29 / 301 bis;
- a paper DAS;
- a CNAS entry declaration for a new hire;
- a salary attestation with gross and net.

---

## 7. Three competitors

| | **PC Paie (DLG)** | **Odoo + Digitaliac « dz_paie »** | **Talenteo / Ratib** |
|---|---|---|---|
| **What it is** | Algerian Windows payroll, the long-time incumbent; works offline and on a network | International business suite with an Algerian payroll add-on; runs in a browser | Algerian cloud HR and payroll, with an employee portal (Ratib also has an Android app) |
| **Price (public)** | From 97 500 DA HT, plus 13 900 DA a year for support | Add-on US$1 097.90 once, plus Odoo US$8.95–16.40 per user per month, plus an integrator | Talenteo on quote. Ratib: 15 000 / 40 000 / 99 000 DA a year (10 / 50 / 200 staff) |
| **What it has that OptiPaie does not** | Bank/CCP transfer statements (CH.50, CH.102); livre de paie in two forms and journals you design; transfer to PC Compta; automatic rappels; several payslips a month; salary grids with history; DAS per CNAS centre | Solde de tout compte; electronic DAS/DAC; G29 and 301 bis; bank transfer file; livre de paie; accounting entries; rappels; overtime at 150/175/200 %; ZKTeco time clocks; employee portal | Employee self-service (payslips, leave requests, documents); time clocks; several sites and CNAS numbers; Ratib: G29, DAS module, Android app |
| **Where OptiPaie is ahead** | Leave, contracts, recruitment, dashboard; Arabic screens; ATS/DRT on the CNAS form | One price, no monthly fee per user; fully offline; no integrator | Works without internet; lifetime licence instead of paying every year; ATS/DRT on the CNAS form |

**The three reasons a customer would switch, most likely first:**
1. **The work after payroll is missing:** the bank list, the livre de paie and the accounting export. The incumbent and the Odoo add-on do all three.
2. **Exit and year-end papers are missing:** the solde de tout compte, G29 / 301 bis, a salary attestation with real pay, and back pay.
3. **No self-service, mobile access or time clock.** These matter to companies with 50 or more staff.

---

## 8. Verdict: the 20 things to change, worst first

**Key:**
- **Size:** S = days, M = 1–3 weeks, L = more than 3 weeks.
- **Type:** Bug = gives a wrong result; Gap = missing; Print = document; Screen = usability.

| # | What is wrong | What it should be | Size | Type |
|---|---|---|---|---|
| 1 | Primes cannot be attached to an employee. Every month's run gives base-only payslips, and every prime is re-typed by hand, monthly. | A list of standing primes on each employee (IEP from seniority, panier, transport, zone…), applied by the month run. | L | Gap (payroll core) |
| 2 | A hire, an exit and the end of a CDD are paid the full month. | Days counted from the hire date and up to the exit date, automatically. | M | Bug |
| 3 | No livre de paie / journal de paie / état des salaires. | One monthly table: every employee, every line, with totals per rubrique; PDF and Excel. | M | Gap |
| 4 | Nothing for IRG: no monthly total, no G50, no G29 / 301 bis. | Monthly IRG total and G50 figures; annual statement per employee with NIN. | M | Gap |
| 5 | No bank, CCP or cash list. The payment method and RIB are stored and never used. | A transfer list by bank, a CCP list, a cash list. | M | Gap |
| 6 | Overtime, night, rest-day and holiday work never paid. « Heures supplémentaires » prints +0,00. The 50 % and rest-day rate settings are never read. | Hours from attendance × the company's rates, on the payslip as a line. | M–L | Bug + Gap |
| 7 | Attendance « present by default » saves nothing. Payroll then flags everyone untouched. The dashboard says 0 present. People not yet hired or already gone are marked present. | Untouched days count as present; hire and exit dates respected everywhere. | S–M | Bug |
| 8 | Leave pays nothing. Carry-over lost. No opening balance. The year's right shown in advance. The leave screen shows 0 for anyone with no request. | 1/12 leave indemnity line; carry-over; opening balances; earned-to-date; the balance shown per employee. | L | Gap + Bug |
| 9 | No solde de tout compte. The « reliquat » needs a leave request to be selected first and ignores earlier years. | At exit: last salary prorated, leave owed (all years), loan balance, one signed document. | M | Gap |
| 10 | A new employee is skipped by payroll until their contract is activated in another module. The single-employee screen pays the same people anyway. | The hire form creates an active contract, or both screens block with the same clear message. | S | Bug + Screen |
| 11 | Sick leave paid in full by the employer by default. Counted in working days. Labelled differently in two places. Not visible on the payslip. | The CNAS rule by default, calendar days, a visible line. | M | Bug |
| 12 | The payslip has no code column, loses Base and Taux on reprint, mixes contributory and non-contributory lines. It has no NIF/RC, no days worked, no absence or leave lines. The advance prints as « Remboursement prêt ». | The accountant's layout: code, libellé, base, taux, gain, retenue, in the legal order. | S–M | Print |
| 13 | The DAS export fails on the employer number written with dashes, after « Tout est prêt ». The demo company itself has dashes. | Accept dashes and strip them, or refuse them in the company form. | S | Bug |
| 14 | The DAC shows two employer amounts (26 % and 25,5 % « à confirmer »). | One figure, decided once with an accountant. | S | Print |
| 15 | Arabic printing: the payslip is mostly French; address digits reversed (24 → 42); word order reversed on leave documents; the loan title prints as empty boxes. | Arabic documents a customer can hand out. | M | Print |
| 16 | Certificates: signature alone on page 2; « Fait à Zone industrielle »; salary attestation shows the base only. | Signature on page 1; the city; brut and net from the last months. | S | Print |
| 17 | A run payslip cannot be completed. The correction cannot add a line, so the only way is delete with a reason, then redo. | Add or remove a line in the correction. | S–M | Screen |
| 18 | With no licence or trial started, payroll still runs but silently ignores attendance and loans. Wrong payslips instead of a block. | Block with a message, or apply them. | S | Bug |
| 19 | No money report anywhere. « Masse salariale » is today's base salaries, not what was paid. The dashboard cannot show a past month. | Masse salariale and employer cost from the payslips, by month, with a month picker. | M | Gap |
| 20 | Panier and transport are exempt from IRG at any amount. A ceiling typed in the catalogue changes nothing. Known defect, still present. | Ceilings applied, after an accountant confirms the rule. | S–M | Bug |

**Just outside the 20:**
- **Leave settings are shared by all companies:** changing one changes the others.
- **Login is off by default.**
- **Religious holidays** are typed by hand every year.
- **Night shifts across midnight** are refused.
- **The approve-leave path** is 4 clicks through a 10-item menu.
- **An advance** takes about 12 clicks on the loan form.
- **Attestations** cannot be printed directly.
- **Expiring contracts are not seen:** the expiring-contract alert is buried among 27 evaluation reminders, and a CDD that ends stays active.

### If I could fix only three things

1. **Standing primes per employee (#1).**
2. **Prorating at hire and exit (#2).**
3. **The month-end papers: livre de paie, IRG/G50 total and bank list (#3, #4 and #5).**

Today, payroll in this program is a calculator: the figures are exact once someone types them, but someone has to type them again every month. After that, the customer must build the payroll journal, the tax figures and the bank list in Excel.

The first two fixes turn « Traiter tout le mois » from 3 clicks that produce wrong payslips into 3 clicks that produce right ones. The third removes the Excel work after payroll. Those three together are what a payroll customer pays for. Everything else in this list matters less than not having to re-type and re-check the month.

### Generic or Algerian?

**It is Algerian where the law is written on a form, and generic everywhere the law is a calculation.**

**On forms, it is Algerian:**
- the IRG scale and the 9 % CNAS are exact to the centime;
- the ATS and DRT print onto the CNAS paper;
- the DAC, DAS and CACOBATPH are there;
- the screens are in Arabic and French.

**On calculations, it behaves like an international HR tool with Algerian labels:**
- leave days are counted but leave is never paid;
- overtime hours are counted but never paid;
- sick leave is paid by the employer;
- the southern wilayas, the reliquat, the religious holidays, panier and transport ceilings, the solde de tout compte, the G50, the bank list and the livre de paie are all absent.

An Algerian accountant will recognise the payslip totals and not much else.

### What would make an accountant recommend it

An accountant recommends the software that saves them work in the last three days of the month and does not embarrass them in front of an inspector. For this program that means:
- a month that runs with all the usual primes already in place;
- partial months paid right;
- a livre de paie they can file;
- the IRG total for the G50;
- a bank list they can send;
- a DAC with one employer figure;
- a payslip laid out the way they lay it out: code, libellé, base, taux, gain, retenue.

The figures already match theirs to the centime, so the work left is everything around them: what gets entered before the calculation and what gets printed after it. An accountant who sees « Traiter tout le mois » produce 30 correct payslips with primes, then one click for the journal and one for the bank list, will recommend it to the next client. An accountant who has to re-type primes and fix three payslips by hand will not, however good the dashboard looks.

---

## Notes and housekeeping

- **Screenshot left out of this folder:** the « Paramètres » screen, because it shows this PC's device ID. Its content is described in the text, never shown.
- **Encoding in the « Rapports » screenshot:** the names of the 10 employees I added show broken accents (« Op�rateur »). That came from my setup script, not from the program, and is not counted anywhere.
- **Test harnesses:** they were written only in separate working folders (`.claude/worktrees/agent-*`) and are not part of the product. Nothing under `src/` was changed.
