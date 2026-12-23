# The employee import refused a customer's file — what happened and what changed (1.68.0)

No personal data is in this document. Rows are named by number, people as « Employé 1 », « Employé 2 »;
identifiers are described by their shape only. The customer's file stays in `docs/import-check/private/`,
which git ignores.

## 1. What the customer saw (reproduced on a copy, with the published 1.66.0 importer)

« 0 employé créé · 0 déjà présent · 12 lignes à corriger ».

The file is our own template (25 columns, exactly our bilingual titles, 12 employees). It was refused because
of FOUR values, the same on every row 2 to 13. Two were in the brief; the other two were found when reproducing it:

| Column | Value in the file | Refused by (1.66.0, `EmployeeImportColumns.cs`) | Why |
|---|---|---|---|
| Sexe | « Masculin » (3 rows), « Féminin » (9 rows) | line 259–262: `TryEnum(Genders, …)` then `Bad(…, "Homme / Femme")` | only Homme / Femme / ذكر / أنثى / 1 / 2 / Male / Female were accepted, while the program's own screens say Masculin / Féminin |
| Personnes à charge | « غير محدد » (12 rows) — not empty, as the brief thought | line 280–283: integer parse then `Bad(…, "nombre entier")` | a word meaning « not specified » was not a number |
| Mode de paiement | « VIR » (12 rows) | line 274–277: `TryEnum(Payments, …)` then `Bad(…)` | only Virement / Espèces / Chèque in full |
| Fin de contrat (CDD) | « غير محدد » (12 rows) | line 311 → `ParseDate` line 324–346: « … illisible » | a word meaning « not specified » was not a date |

The cells themselves: the sex, payment, contract and situation cells are Excel text; birth and hire dates are real
Excel date cells; the salary is an Excel number; the social-security numbers (12 digits, one of them beginning with
three zeros) and identity numbers (18 digits) are Excel **text** cells, so no digit was lost in the file.

The five columns the brief lists (Indemnité panier, Indemnité transport, Salaire brut total, Retenue sécurité sociale,
Net à payer) are **not in this file**: its columns 26 to 30 have no title and no value. They are handled anyway (part 5).

Smallest edit with the installed program (sent first): replace Masculin → Homme, Féminin → Femme, VIR → Virement, and
empty the « Personnes à charge » and « Fin de contrat (CDD) » columns. Proved on a copy: 12 to create, 0 refused.

## 2. The rule now (1.68.0)

- Only the family name and the first name are required (and the family name in French letters, the owner's rule of
  2026-12-19: the payslip is always French). Nothing else stops a row.
- A value the program cannot read is left empty or set to its default, the employee is created, and the value is
  listed with its row and column so it can be finished in the employee's file.
- An empty cell — or « غير محدد », « néant », « - »… — is never an error and never a note.
- When the pay depends on a value the file did not give (hire date, salary, end of a CDD), the employee is created
  and **his contract waits as a draft**: he is never paid on a guessed salary or date. The note says so.
- The « Importer » button is never greyed out. When there is nothing to create, the press answers with one sentence.

## 3. How each value is read

| Field | Accepted (any case, with or without accents, spaces trimmed, Arabic digits) | Otherwise |
|---|---|---|
| Sexe | Masculin, Masculine, Homme, H, M, Mâle, Male, 1, ذكر, مذكر, رجل · Féminin, Feminin, Féminine, Femme, F, Female, 2, أنثى, مؤنث, امرأة | Homme + note (*) |
| Counts | empty → 0; « 3 », « 3 enfants » → 3 | negative / unreadable → 0 + note |
| Dates | Excel date, Excel serial, JJ/MM/AAAA, JJ-MM-AAAA, JJ.MM.AAAA, AAAA-MM-JJ, two-digit years, a year alone | empty + note |
| Ambiguous dates | « 05/04/2020 » read day first (5 April) and noted; « 12/25/2020 » read as 25 December and noted | |
| Identifiers (N° SS, pièce d'identité, RIB) | kept as text, byte for byte: leading zeros kept, never « E+ », Excel's leading apostrophe removed, inner spaces and dashes kept | a cell Excel stored as a number is noted: its zeros may already be gone in Excel |
| Money | « 50 900 », « 50900 », « 50 900,00 », « 50900.00 », « 50 900 DA », « دج » | 0 + note |
| Payment | Virement, Virement bancaire, VIR, Banque, CCP… · Espèces, Cash… · Chèque… | Virement + note |
| Text | any script, any length (the database has no length limit, so nothing is ever cut) | — |

(*) The brief asked for an EMPTY sex. The program has no empty sex: the database refuses it (`CHECK (Gender IN (1, 2))`)
and the CNAS declarations need it. So an unreadable sex becomes « Homme », and the note says « à vérifier dans la fiche ».
This is the one place where the brief's rule is not met to the letter.

Duplicates: same N° SS first; then same name + first name + birth date; then same name + hire date; then, only for a
row with no N° SS and no dates at all, the name alone. A duplicate is « déjà présent, non modifié », with its row.

## 4. The template audit (part 5.3) — every column our own files print that the importer refused before

| Column / value | Before | Now |
|---|---|---|
| « Masculin », « Féminin » (the words on the employee screen) | refused | read |
| « Virement bancaire » (the on-screen word) | refused | read |
| « Veuf / Veuve », Arabic متزوج(ة), مطلّق(ة), أرمل(ة) | refused | read |
| « تمهين », « تربص » (Arabic contract words on screen) | refused | read |
| « Avec ou sans contrat » — the last column of our own EXPORT | ignored | read: « Sans contrat » comes back |
| « Indemnité panier (DA) », « Indemnité transport (DA) » | ignored | read: they become the employee's standing « Prime de Panier » / « Prime de Transport » (a fixed monthly amount) |
| « Salaire brut total », « Retenue sécurité sociale », « Net à payer » | listed as « ignorées » | listed as « calculées par le programme » — read, never stored |

## 5. Proofs

| # | What | Result |
|---|---|---|
| P1 | The customer's own file (copy, temporary database) | **12 of 12 created, 0 refused**, 12 active contracts, 0 values completed; identifiers byte for byte identical to the file: 20 of 20 (12 N° SS + 8 identity numbers); the N° SS beginning with three zeros kept its zeros |
| P2 | Our template exported, filled as its titles say (incl. Féminin, Virement bancaire, 42 000,00, panier 4 400,00), imported | 0 errors, 0 completed values, 0 ignored columns; then our own export re-imported: 0 new, 2 already present, 0 errors |
| P3 | 26 spellings of the sex + 3 nonsense values | 29 of 29 created; only the 3 nonsense rows are noted |
| P4 | Titles only, no row | no crash; one sentence: « Le fichier ne contient aucune ligne d'employé… » |
| P5 | No title row / titles in another order | the first employee is kept (columns become « Colonne A, B… »), the mapping lets it through: 2 of 2; reordered titles match by name |
| P6 | 12 digits beginning with three zeros, 18 digits, apostrophe, zero-pad number format, plain number | every string exact; never scientific notation |
| P7 | 8 date forms | all read; the 3 ambiguous ones (05/04, two-digit year, month first) noted; a real Excel date cell never noted |
| P8 | 300 rows (all columns, panier + transport) | read + preview 0,06 s, total 0,22 s, managed memory +5,4 MB; the screen reads the file once, then commits in one transaction |
| P9 | A text file renamed .xlsx; a half-cut .xlsx | read fails with an exception the employee screen turns into one sentence (« Ce fichier ne peut pas être lu… »), details only in the log |
| P10 | Full suite, 22 payslips, money balance, nine upgrade paths | Suite 2 370 passed, 0 failed (226 + 244 + 1 600 + 300). Screens 83 passed, 1 skipped as before. 22 payslips: hash `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, unchanged. Money balance 0,00. Nine upgrade paths: all open, 36 payslips each. Same month on two copies: identical. Sign-in 76 of 76, same screens as 1.63.0. Speed, menu and click checks pass. **PASS** |

## 6. Test expectations that changed (old rule → new rule)

The import tests that encoded the old refusals were rewritten to the new rule; each old expectation is kept as a
comment next to the new one.

| Test | Old expectation | New expectation |
|---|---|---|
| `FileWithErrors_ImportsTheGoodRows…` | 3 refused (no name, bad salary, bad date), 57 created | 1 refused (no name), 59 created, 57 active contracts + 2 drafts |
| `MissingRequiredColumn_IsBlocked_AndNamed` | no salary column blocks the whole file | the salary column is not required: created with a draft contract; the NAME columns still block, nothing written |
| `MessyFile_Preview…` / `ACustomersOwnColumnNames…` / `Import_WithTheRealJournal…` | 6 refused, 44 created | 1 refused (no name), 49 created, 45 active + 4 drafts, re-import creates 0 |
| `The_employee_export_carries_a_column…` | the « Avec ou sans contrat » column is ignored on re-import | it is read; nothing is ignored |

These changed because the LAW changed (only the name stops a row), not to bless a defect: in every case the row the
old test expected to be refused is now created, its contract waits as a draft when the pay depends on the missing
value, and the value is listed for the customer.

## 7. Nothing removed

The mapping panel, every button, every column and every screen are where they were. Added: the « Valeurs complétées
automatiquement » list, the « colonnes calculées » line, the report file offer, three columns in the template.
