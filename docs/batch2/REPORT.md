# Batch two — close the month without Excel

**Where:** Paie → **Clôture du mois** (button next to « Primes fixes »). It is one window with three tabs: Livre de paie · IRG et cotisations · Paiements.

Everything in it is read from the payslips already saved (active ones only). Nothing is recalculated, nothing is written, and nothing has to be configured. There is no migration. The payroll engine, the existing screens and the existing workflows are untouched; the only change to an existing screen is one extra button.

## 1. Documents (Arabic + French, checked at 200 dpi)

`pdf/` holds 16 PDFs and `png/` holds their 200 dpi renders:

| Document | FR | AR |
|---|---|---|
| Livre de paie — month (summary per employee, totals per element, per-employee detail) | `livre-de-paie-mois-fr.pdf` | `livre-de-paie-mois-ar.pdf` |
| Livre de paie — year (month-by-month + year totals) | `livre-de-paie-annee-fr.pdf` | `livre-de-paie-annee-ar.pdf` |
| IRG / CNAS totals — month (G50 box, CNAS box, per employee) | `irg-cnas-mois-fr.pdf` | `irg-cnas-mois-ar.pdf` |
| IRG / CNAS totals — year | `irg-cnas-annee-fr.pdf` | `irg-cnas-annee-ar.pdf` |
| Ordre de virement — bank | `virement-banque-fr.pdf` | `virement-banque-ar.pdf` |
| Ordre de virement — CCP | `virement-ccp-fr.pdf` | `virement-ccp-ar.pdf` |
| Cash list (with signature column) | `especes-fr.pdf` | `especes-ar.pdf` |
| Cheque list (with signature column) | `cheque-fr.pdf` | `cheque-ar.pdf` |

Each page was checked up close: numbers, rates (`10 %`, `+100 %`), the Arabic company address with a digit, a very long Arabic prime label (it wraps inside its cell), RIBs, page numbers and the Arabic month names (جانفي…ديسمبر). An employee's detail block never splits across a page break.

On the customer's pages there is no "unconfirmed", no internal code and no reconciliation chatter. If the figures do not reconcile, the page is **refused** and not printed.

The screens are at 1366×768 in FR and AR (`screens/`). Every button is visible, and long headers (« CNAS employeur », « اشتراك صاحب العمل ») wrap onto two lines instead of being cut.

Excel exports: Arabic sheets run right-to-left, and RIBs are stored as text (leading zeros kept). CSV for the bank: `N°;Nom et prénom;RIB;Montant`, UTF-8.

## 2. Reconciliation proof

These rules are enforced for every document, every time:

- each payslip: gain lines = brut, and brut − CNAS employee − IRG − deduction lines = net (to 0,005);
- the document's totals = the sums read straight from the stored payslip columns;
- the element totals = the brut;
- the CNAS figures = the CNAS declaration (DAC) the program already produces for the same period;
- the payment lists + the employees named as not listed = the month's total net.

If any of these fails, the employee and the month are named in FR and AR, and printing and export are refused. A test tampers with one stored payslip to prove it.

**On a copy of the real database** (new build, every saved month):

| Month | Payslips | Brut | CNAS sal. | CNAS empl. | IRG | Net | Reconciled | = DAC | Payment lists = net |
|---|---:|---:|---:|---:|---:|---:|---|---|---|
| 07/2026 | 20 | 1 183 000,00 | 106 470,00 | 307 580,00 | 138 191,19 | 893 338,81 | yes | yes | yes |
| 08/2026 | 1 | 30 000,00 | 0,00 | 0,00 | 0,00 | 30 000,00 | yes | yes | yes |
| 11/2026 | 18 | 1 066 000,00 | 95 940,00 | 277 160,00 | 124 844,29 | 820 215,71 | yes | yes | yes |
| Year 2026 | 39 | 2 279 000,00 | | | | 1 743 554,52 | yes | | |

Each figure equals an independent SQL sum over the stored payslips.

**Test fixture** (`MonthCloseBatchTwoTests`, 9 tests). It has 6 employees covering bank, CCP, cash and cheque, one with no RIB and one with a short RIB. January 2026: brut 318 407,68 · cotisable 318 407,68 · CNAS 28 656,69 / 82 786,00 · imposable 289 750,99 · IRG 32 027,10 · net 257 723,89, equal to the DAC. The year view = January + February.

## 3. Click counts (measured in the sandbox through UI Automation)

| Task | Clicks | Budget |
|---|---:|---:|
| Livre de paie of the latest month: **Paie** → **Clôture du mois** (latest closed month preselected, produced on open) | **2** | ≤ 3 |
| The month's tax totals: + tab **IRG et cotisations** | **3** | ≤ 3 |
| The bank transfer list: + tab **Paiements** (Bank list shown first) | **3** | ≤ 3 |
| Print / export any of them: **Exporter PDF** (or Excel / CSV) → **Save** on the proposed file name | **2** | ≤ 2 |
| Another month | +2 (open the list, pick) | |
| The year view | +1 (« Toute l'année ») | |

## 4. Same month, same database: 1.46.0 vs the new build

See `same-month-before-after.md`. On two identical copies of the real database, November 2026 was run with the shipped 1.46.0 and with the new build:

- 18 payslips each, **0 different** (every figure, every line);
- both totals: brut 1 066 000,00 / 1 066 000,00 · CNAS 95 940,00 + 277 160,00 / same · IRG 124 844,29 / 124 844,29 · **net 820 215,71 / 820 215,71**;
- the 22 payslips saved before the run are unchanged in both copies;
- all 38 other tables are identical, apart from clock timestamps.

**22-payslip hash:** `d3ebe744af804c9d4bc850b78356e59d8513980f09608b6cc8b84ba6daefea6b` (`docs/legal-deductions/recompute-batch2.txt`, byte-identical to `recompute-batch1-before.txt`; the stored-vs-recomputed dump is identical too).

**Suites:** OptiPaie.Tests 1997/1997 · OptiPaie.UiTests 29 passed, 1 skipped (as before), 0 failed.

## 5. Bank format — what was chosen and why

No public national format exists for a company's bulk salary file in Algeria. Interbank clearing (ATCI, the Banque d'Algérie's télécompensation) runs between banks. Each bank's e-banking or « virement multiple » service has its own import template, and the published price lists bill multiple transfers per beneficiary. So the program produces what every bank accepts and every template needs:

1. A printed **« Ordre de virement collectif »**, signed by the employer. It carries the company, its account, the month, and per employee: name, 20-digit RIB grouped as bank / branch / account / key, and amount, plus the total and the number of beneficiaries. This is the paper every bank takes at the counter.
2. **Excel**, with the RIB as text, so no bank code loses its leading zeros.
3. **CSV** `N°;Nom et prénom;RIB;Montant` for pasting into a bank's import screen.

CCP is told apart from bank by the bank code **007** (Algérie Poste, RIP `007 99999 …`). Cash and cheque each get their own list with a signature column.

An employee paid by transfer without a RIB, or with a RIB that is not 20 digits, is **named** with the amount, in FR and AR, never silently dropped. The lists plus these names always add up to the month's net.

Sources: [Banque d'Algérie — paiements de masse](https://www.bank-of-algeria.dz/finance-islamique-reglement/), [Al Baraka — conditions de banque 2025](https://www.albaraka-bank.dz/wp-content/uploads/2025/06/CONDITIONS-DE-BANQUE-2025-1.1.pdf), [BDL — conditions de banque 2024](https://www.bdl.dz/wp-content/uploads/2024/05/condition-de-banque-2024.pdf), [Algérie Poste — retrouver son RIP](https://www.algerie360.com/algerie-poste-explique-comment-retrouver-son-rip/), [RIB et CCP en Algérie (guide, non officiel)](https://fr.scribd.com/doc/270603329/Calcul-Rip-Rib).

## 6. Legally unconfirmed — for you, never printed on the customer's page

1. **G50:** the exact line or rubrique the IRG-salaires figure goes on is unconfirmed, so we print the amount, not a line number. Companies under the IFU regime use other forms (G50 ter / G12); not handled.
2. **Annual statement:** the yearly view is our own recap. It is not the official annual salary statement (état 301 bis / G29), which is not produced.
3. **Employer CNAS split:** we print exactly what each payslip froze (it equals the DAC). The 26 % vs 25 % + 0,5 % split is not broken down and not confirmed.
4. **RIB key:** only the length (20 digits) is checked. The key algorithm for Algerian RIB/RIP is not public in any official source found, so a wrong key is not caught.
5. **CCP = bank code 007:** from Algérie Poste's RIP structure and an unofficial guide, not from an official specification.
6. **Per-bank import files:** no bank has been tested importing our Excel/CSV. The printed signed order is the safe path.
7. **Livre de paie formalities:** whether a computer-printed livre de paie must be numbered and initialled (coté / paraphé) by the authorities, or kept in a bound register, is unconfirmed. We print page « x / n » and nothing else.
8. **Arabic titles** (دفتر الأجور, الضريبة على الدخل المقتطعة من الأجور…) have not been reviewed by an Algerian accountant.
