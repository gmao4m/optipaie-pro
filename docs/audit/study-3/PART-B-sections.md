# Study 3, Part B: every section, on screen, in French and Arabic

**Test company and captures**
- The test company is « SARL Étude 50 »: 50 invented employees with one year of use (payslips, attendance every day, leave, advances, loans, contracts, documents, equipment, training, evaluations).
- Every menu section and 9 windows were opened in the real program at 1366 × 768 (an ordinary laptop), once in French and once in Arabic.
- The captures are in `screens/fr` and `screens/ar` (58 pictures, invented data only).
- Click counts start from the left menu, and typing is not counted.

**How the captures can mislead**
- They are taken right after opening, without scrolling.
- The Arabic captures show the **text** correctly, but not always the right-to-left **layout**: three windows came out mirrored by the capture tool. Arabic findings below are therefore about words, not about which side things sit on.

---

## Broken: a list of what does not work today

1. **The month close refuses to print for any month with an unpaid absence.** This is the most serious finding in the study.
   - Since 1.52, an unpaid absence is shown as its own line on the payslip, while the gross is already reduced by it. The month-close check adds up the lines, finds the absence "missing" from the gross, and refuses: « Les totaux ne correspondent pas aux bulletins : impression refusée ».
   - The gap for each named payslip is exactly one day's absence (AMRANI Bilal: 110 000 / 30 = 3 666,67).
   - Count: 239 of the 600 payslips on the test company. On the copy of the owner's own data: 0 of 22, because those payslips have no absence.
   - Effect: a customer with one absent day cannot print the livre de paie, the IRG/CNAS totals or the payment lists. They go back to Excel.
   - Code: the check is `MonthCloseService.cs:184-199` (gains must equal gross).
   - The payslip figures themselves are right: net = gross − CNAS − IRG − real deductions. The check is wrong, not the pay.
2. **New employee: the hiring date starts at « 01/01/0001 »** (window « Nouvel employé »). The first form a new user fills shows a nonsense date.
3. **The left menu is cut at 1366 × 768.**
   - « Évaluation & prom… » is sliced by « Paramètres ».
   - Contrats, Formation, Biens, Attestations, Archive and Rapports sit below a thin scroll bar that nothing points to.
   - A new user does not know those sections exist.
4. **Cut text in several places:**
   - the payroll mass on the dashboard reads « 4 795 917 D/ »;
   - the « Alertes » label is hidden under the « 9+ » badge;
   - the title « Présence » is cut by the « < » button;
   - in Contrats, names lose their ends in French (« BENALI Khadid ») and their first letters in Arabic (« ENALI Khadidja »);
   - window titles are cut at the top in d03, d04, d05 and d09 (Arabic).
5. **Counts that are wrong:**
   - The dashboard and the whole-month window say « 6 employés ont une avance » for 5 people: HADDAD Mohamed has two advances and is counted twice.
   - « Accordé ce mois 1 237 000,00 » (Suivi des avances) is the total for all time, not for this month.
6. **Leave balances that do not add up on screen:**
   - Congés shows Reliquat 30 + Acquis 27,5 − Pris 6 = 51,5, but « Disponible » says 54.
   - The employee card shows « Droit 30 · Jours pris 8 · Solde restant 52 », but the carried-over balance that explains it is not shown.
   - The computed balance may be right; the screen does not show the parts that make it, so the user cannot check it.
7. **The new advance/loan window shows an empty green bar** under « Mensualité ».

---

## Section by section

### Employees
- **Does well:**
  - « Exporter » gives the list in Excel (xlsx) or CSV;
  - « Modèle » gives an import sheet;
  - the import maps columns and refuses duplicates.
- **Missing:**
  - an employee count;
  - filters by department, contract and active/left (only one search box);
  - column headers and sorting;
  - selecting several employees at once (one at a time only).
- **Confusing:** « Modèle » does not say it is the import template.
- **Clicks, add an employee:** Employés → « Nouvel employé » → Enregistrer = 3. Should be 3; it is fine.
- **Broken:** the 01/01/0001 hiring date (above).

### Attendance (Gestion du pointage)
- **Does well:**
  - today's list opens with everyone present;
  - one click per exception, saved by itself, with live counts and a rest-day banner;
  - after the fix it opens in 0.20 s at 200 employees (it was 2.30 s).
- **Missing:**
  - a search box on the daily list (50 rows);
  - an Excel export of the three attendance reports (PDF only).
- **Confusing:**
  - one section has four names: « Gestion du pointage » (menu), « Présence » (title), « Matrice de présence » (dashboard) and « Révision du mois (matrice) »;
  - the legend lists R / J / M, but the rows show P / A / C / ½ and « … », and « h+ » is not explained;
  - in Arabic the status letters are French letters.
- **Clicks, mark one absent:** Pointage → « A » on the row = 2. Good.
- **Broken:** none beyond the cut title.

### Leave (Congés)
- **Does well:**
  - a full request flow (draft → submitted → accepted);
  - balances as of a date;
  - team balances in PDF and Excel.
- **Missing:**
  - accepting several requests at once;
  - showing how « Disponible » is made up (reliquat + acquis − pris ± corrections).
- **Confusing:**
  - « Congé maladie » is marked « Payé (employeur) », which an accountant will question (in Algeria CNAS pays sick days);
  - in Arabic the date range arrow reads backwards (« 11-10-2026 ← 18-10-2026 ») and Formation uses the other arrow.
- **Clicks, a leave from request to accepted:** Congés → Nouvelle demande → Soumettre → select → Accepter = 5. Should be 3 for the owner (create as accepted).
- **Broken:** the balance arithmetic on screen (above).

### Payroll (Paie)
- **Does well:**
  - one employee's payslip previewed live;
  - the whole month in one window, with a check before it runs;
  - loans can be postponed one by one.
- **Missing:** the payroll screen does not show CNAS and IRG as lines; they only appear in the totals bar.
- **Confusing:**
  - « Clôture du mois », « Primes fixes » and « Traiter tout le mois » all sit at the same level;
  - on 14 December the strip says « 64 h travaillées » next to a full month's salary;
  - « 110000,00 » next to « 110 000,00 »;
  - **in the whole-month window, « Prêts 50 » means *ready*, right above a list of *loans* (« Prêt »)**;
  - the footer says « 1 net sous le SNMG » while « À vérifier » shows 0 and it does not say who.
- **Arabic:** the attendance strip, « Salaire de base » and « Calcul à jour » are still French. This is the most-used screen.
- **Clicks:**
  - one payslip: Paie → employee → Aperçu → Enregistrer = 4;
  - whole month: Paie → Traiter tout le mois → Revérifier → Lancer = 4.
  - Both are good.
- **Speed:** the whole month for 200 employees took 7.8 s and now takes about 4 s; for 50 employees it takes under 1 s.

### Payslips (Archive)
- **Does well:**
  - opens in 0.1–0.2 s at any size (it was 1.1 s at 200);
  - preview, print and correct a payslip.
- **Missing:**
  - search by name;
  - the month total;
  - « Net » written on the amount column;
  - **any export: no Excel and no « print the month » from here** (batch print is only in the whole-month window).
- **Confusing:** in Arabic the months are written in French (« Novembre 2026 », « Tous les mois »).
- **Clicks, reprint one payslip:** Archive → month → row → Imprimer = 4. Should be 3 with a name search.

### Advances and loans (Prêts & avances, Suivi des avances)
- **Does well:**
  - each advance or loan has a schedule, a ledger and a postpone option;
  - the follow-up exports to Excel;
  - the program refuses with a sentence, not a code.
- **Missing:**
  - the employee's salary and the legal limit shown while typing the amount;
  - names on the filters (« Tous / Tous / Tous »).
- **Confusing:**
  - two sections, « Prêts & avances » and « Suivi des avances », whose titles are « Prêts et avances » and « Avances et prêts »;
  - « Mensualité » for a one-time advance;
  - a rule (« Minimum que l'employé garde… 33,3 % ») and its « Enregistrer » button on the list screen;
  - « Reste dû 0,00 » in red on finished loans;
  - « Prêts en cours 6 » mostly counts advances.
- **Clicks, give an advance:** Prêts → Nouvelle avance ou prêt → Enregistrer = 3. Good.
- **Speed:** 1.0 s to open at 200 employees (3 049 database reads, three per loan). It grows in step with the number of loans; not fixed in this study.

### Contracts
- **Does well:** a contract PDF and renewal tracking.
- **Missing:**
  - search, filter and bulk renewal;
  - in a new contract, the salary and post are not filled from the employee;
  - no warning when the employee already has a CDI in force.
- **Broken:** cut names (above).
- **Clicks, a new contract:** Contrats → Nouveau → Enregistrer → Activer = 4. Should be 3 (save and activate in one step).

### Documents and declarations (CNAS, ATS/DRT, certificates, IRG/CNAS totals)
- **Does well:**
  - DAS files in the official CNAS format;
  - a readiness check before declaring;
  - ATS/DRT printed onto the pre-printed form, with a calibration page.
- **Missing:**
  - « N° employeur CNAS manquant » has no button to go and fill it in;
  - **no G50 form**: the IRG amount is copied by hand from « IRG et cotisations »;
  - DAC and ATS/DRT are PDF only, with no Excel.
- **Confusing:**
  - « 49 salarié(s) prêt(s) » while the whole file is blocked by the missing number;
  - two menu entries both start « Attestations… »;
  - Arabic lines inside French boxes (« Éléments exonérés »).
- **Arabic:** **the ATS/DRT screen is almost entirely French** (every heading, field, column and the main button). This is the worst Arabic screen.
- **Clicks, one ATS:** Attestations CNAS → employee → Construire le tableau → Générer = 4. Good.

### Reports
- **Does well:** 16 ready reports, each in PDF and CSV, and every figure leads to its list.
- **Missing:**
  - **no payroll cost by department**;
  - no comparison with last year;
  - no Excel (xlsx), only CSV;
  - no report built by the user.
- **Confusing:**
  - « Rapports transversaux prêts à l'emploi »;
  - « Exporter » does not look like a button;
  - the month list looks disabled.
- **Arabic:** the report itself (headings, columns, totals) is entirely in French, and the brackets are garbled (« (Effectif (roster »).
- **Clicks:** Rapports → report → Exporter = 3. Good.

### Dashboard
- **Does well:**
  - the monthly pulse lines (advances to withhold, payroll done);
  - the six-month trend;
  - workforce figures that lead to their lists;
  - now 0.02 s at 50 employees and 0.5 s at 200.
- **Confusing:**
  - « À traiter 0 » and « Rien à traiter — tout est à jour » while CNAS is blocked, 50 evaluations are late, the month close refuses to print and the bell shows 9+;
  - « Présents aujourd'hui 50 » only means nobody was marked absent;
  - « Départs retraite 3 » next to « 4 déjà en âge »;
  - « دج » here but « DA » elsewhere in Arabic.
- **Broken:** the cut payroll figure; « 6 employés » for 5 people.

### Evaluation
- **Does well:** a yearly period, a quick « Évaluer maintenant », and behaviour notes.
- **Confusing:**
  - « Aucune évaluation… créez une période » shows above « Évaluation 2026 : 50 employé(s) à évaluer »;
  - three competing buttons: « Évaluer maintenant », « Nouvelle période », « Traiter »;
  - « Exporter Excel » writes a CSV file;
  - in Arabic, the period name « Évaluation 2026 » is French inside an Arabic sentence.

### Training
- **Does well:** sessions, participants, costs and expiry follow-up.
- **Missing:** no export from the screen (only through Rapports); no filter.
- **Confusing:**
  - six courses from February to July 2026 are all still « Planifiée » with « 0 / n » passed;
  - nothing tells the user to close them;
  - « Interne » paired with an outside trainer;
  - the status pill is invisible on grey rows.

### Equipment (Biens & équipements)
- **Does well:**
  - an owner can be chosen at creation;
  - items not returned by people who left show on the dashboard.
- **Confusing:** the status pill fades on grey rows. (« Tenue de travail » under « Ordinateur » is a fault in the test data, not the program.)
- **Missing:** no export from the screen; no filter.

### Archive
See Payslips above.

### Settings
- **Does well:**
  - backup and restore;
  - licence and update;
  - the IRG/CNAS switch is admin-only and recorded in the journal.
- **Confusing:**
  - **that risky switch is the second item on the page, with an English « ON »**;
  - « Taux CNAS salarié 9 % » is shown read-only with no word on why;
  - « mouvements CNAS, ATS/DRT, CACOBATPH ».

### Users and online users
- **Does well:**
  - five roles;
  - activate, deactivate, reset a password;
  - the PCs linked to an online user can be seen and removed.
- **Confusing:**
  - how the owner account relates to the users list;
  - « Utilisateur en ligne » (« مستخدم أونلاين » in Arabic) is not explained;
  - the initial-password box has a different style from the other boxes.
- **Clicks, add a user:** Utilisateurs (top bar) → Ajouter → Enregistrer = 3. Good.

### Fingerprint devices (Pointeuse)
- **Does well:**
  - a 4-step setup;
  - daily reading in 2 clicks;
  - a USB file path for devices without a network.
- **Confusing:** the step tabs look like buttons.
- **Clicks, the daily read:** Pointage → Lier une pointeuse → « Lire toutes les pointeuses » = 3. Should be 1, from the attendance screen.

### Import and export
- **Does well:** employees in and out (xlsx/csv, column mapping, refusal of duplicates); fingerprint files in.
- **Missing:**
  - no import of pay variables (bonuses, overtime, absences) from Excel;
  - no import of opening balances for loans;
  - leave opening balances are typed one by one.

---

## Arabic only: French text still on Arabic screens

Thirteen screens out of 28 still show French: 04, 05, 06, 12, 16, 17, 18, d01, d02, d03 and d04, plus 14 and 19 in part.

| Worst first | What |
|---|---|
| 1 | ATS/DRT attestations: almost the whole screen |
| 2 | Reports: the report itself (headings, columns, totals) |
| 3 | Month close: every warning line is in French above its Arabic copy |
| 4 | Payroll: the attendance strip, « Salaire de base », « Calcul à jour » |
| 5 | French month names: Archive, employee card |
| 6 | Words made by the program: « Actif », « Nouvel employé » (window title), « employé(s)… prêt(s)… bloqué(s) », « attestation(s) délivrée(s) », « Évaluation 2026 », « ON » |
| 7 | CNAS: the exempt-items box in two languages |
| 8 | Brackets and arrows reversed in mixed text: « °N », « (Excel (CSV », the leave date arrow |
| 9 | « DA » on most screens, « دج » on the dashboard |
| 10 | Attendance status letters P/A/C/R/J/M are French letters |

---

## Every reason an accountant would still open Excel

Checked in the code, not guessed. **12 reasons remain.**

1. **The month close refuses to print when anyone has an unpaid absence** (Broken, item 1). Until this is fixed, the livre de paie, the IRG/CNAS totals and the payment lists of most real months must be rebuilt in Excel.
2. **No accounting entries:** no journal with debit/credit lines and account numbers (421, 431, 4421, 6311…). The livre de paie has the totals, but the accountant types the entries.
3. **No payroll cost by department or cost centre:** the livre de paie has no department column, and the workforce figures count people, not money.
4. **No bank-specific transfer file:** one generic CSV (N° ; Nom ; RIB ; Montant) and a list per bank code. There is no file in a given bank's portal format and no Algérie Poste (CCP) file.
5. **No G50 form:** the IRG and CNAS amounts are copied by hand.
6. **No comparison with last year** (month vs same month of N-1, year vs year).
7. **No « what if »:** no simulation of a raise, a new hire or a bonus before saving.
8. **No payroll budget** against actual.
9. **The payslips of a month are not in Excel:** the Archive has no export, and payslips are PDF only.
10. **DAC, ATS/DRT, attendance reports and contracts are PDF only.**
11. **Reports are CSV, not real Excel**, with no report the user can build (choose columns, filter, group).
12. **No Excel import of pay variables** (bonuses, overtime, absences) or opening loan balances.

Already done, so not counted: the livre de paie in Excel; the IRG/CNAS totals in Excel; the payment list per bank in Excel/CSV; the employee list in and out; leave balances in Excel; the advance follow-up in Excel.
