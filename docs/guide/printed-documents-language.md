# Every printed document and its language (1.64.4)

The rule (owner, 2026-12-17): a document that **leaves the company** is always printed in French; a document that
**stays inside** follows the language of the program. Every document the program prints or exports is listed here.

Legend: **G1** = always French · **G2** = follows the program's language · **ASK** = the owner decides (not changed).

| # | Document | Where it is printed | Group | State in 1.64.4 |
|---|---|---|---|---|
| 1 | Bulletin de paie (payslip, also the « rectificatif ») | Paie, Archive, Traiter tout le mois | G1 | Always French. Same PDF in both modes (tested byte for byte). |
| 2 | Fiche de paie simplifiée (employee without a contract) | Paie, Archive | G2 | Follows the language (unchanged). |
| 3 | Solde de tout compte / end-of-service paper (both forms) | Contrats › fin de contrat | G1 | Now always French. |
| 4 | Attestation de travail · attestation de salaire | Attestations de travail | G1 | Now always French (the Arabic second column was removed from the paper). |
| 5 | ATS / DRT (CNAS forms) | Déclarations › Attestations | G1 | Month names now always French. The form's own DRT language choice is unchanged. |
| 6 | Mire de calibrage (printer test page) | Déclarations › Attestations | — | No words: not concerned. |
| 7 | DAS (file and paper) | Déclarations CNAS › DAS | G1 | Already French. |
| 8 | DAC (file and paper) | Déclarations CNAS › DAC | G1 | Already French. |
| 9 | Contrat de travail (CDI/CDD) | Contrats | G1 | Already French. |
| 10 | Décision de congé | Congés | ASK | Unchanged (follows the language). |
| 11 | Attestation de solde de congé (one employee) | Congés | ASK | Unchanged (follows the language). |
| 12 | Attestation de solde de congé (the other model, from the balances screen) | Congés › Soldes | ASK | Unchanged. |
| 13 | Congé paper of one request (demande) | Congés | G2 | Follows the language (unchanged). |
| 14 | Leave balance sheet of one employee | Congés | G2 | Follows the language (unchanged). |
| 15 | Soldes de congés de l'équipe (PDF + CSV) | Congés › Soldes | G2 | Translated (see the report agent's work below). |
| 16 | Livre de paie (PDF + Excel) | Clôture du mois | G1 | Now always French. |
| 17 | Totaux IRG / CNAS du mois | Clôture du mois | ASK | Unchanged (follows the language). |
| 18 | Bank and CCP payment lists | Clôture du mois | G1 | Now always French. |
| 18b | Cash and cheque lists (signed in the office) | Clôture du mois | G2 | Follow the language. |
| 19 | Payment file (CSV for the bank) | Clôture du mois | G1 | Already French. |
| 20 | Archive export (Excel) | Archive | G2 | Follows the language (unchanged). |
| 21 | Registre du personnel | Employés | G1 | Now always French. |
| 22 | Attestation de formation | Formation | ASK | Unchanged. |
| 23 | Fiche d'évaluation | Évaluation | ASK | Unchanged. |
| 24 | Employee dossier (PDF) | Fiche employé | G2 | Translated. |
| 25 | The 17 Rapports reports (PDF + CSV), except CACOBATPH | Rapports | G2 | Translated. |
| 26 | CACOBATPH reports | Rapports | G1 | Kept French (they go to the CACOBATPH fund). |
| 27 | The 3 attendance reports (PDF) | Pointage › Rapports | G2 | Translated. |
| 28 | Loan and advance ledger of one employee (PDF) | Prêts & avances | G2 | Translated. |
| 29 | Loans month report (PDF + Excel) | Suivi prêts & avances | G2 | Follows the language (unchanged). |
| 30 | Performance report (PDF) | Évaluation | G2 | Arabic letters now print (font fixed). |
| 31 | Employee import template (Excel) | Employés › Importer | ASK | Unchanged: its headers are French and Arabic on purpose so the import reads either. |
| 32 | Employee export (Excel) | Employés › Exporter | ASK | Unchanged: same bilingual headers, so an export can be imported again. |
| 33 | Recovery code printout | First start / Paramètres | ASK | Unchanged: bilingual, it is printed before a language is chosen. |
| 34 | Device report (pointeuse) | Pointeuse | — | Technical report for support, not a document. |
| 35 | Slowness diagnostic | Aide | — | Technical report for support, not a document. |

## The owner's decisions needed (nothing changed for these)

| # | Document | Why it is unclear |
|---|---|---|
| 10 | Décision de congé | It is an internal decision, but the employee may show it to an administration or a bank. |
| 11 / 12 | Attestation de solde de congé | Usually stays in the file, but an « attestation » is often asked by an outside body. |
| 17 | Totaux IRG / CNAS | A worksheet for filling the G50 and the CNAS forms: does the accountant outside the company read it? |
| 22 | Attestation de formation | The employee may take it to another employer. |
| 23 | Fiche d'évaluation | Internal, but may be shown to the labour inspector in a dispute. |
| 31 / 32 | Import template / export | Bilingual on purpose: one language would stop a file made in the other language from importing. |
| 33 | Recovery code printout | Printed before the user chooses a language. |
