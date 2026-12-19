# Every printed document and its language (1.65.0)

The rule (owner, 2026-12-17): a document that **leaves the company** is always printed in French; a document that
**stays inside** follows the language of the program. Every document the program prints or exports is listed here.

Legend: **G1** = always French · **G2** = follows the program's language · **both** = both languages on purpose.

| # | Document | Where it is printed | Group | State in 1.65.0 |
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
| 10 | Décision de congé | Congés | G2 | Stays in the company: the program's language, one language only (it mixed both before). |
| 11 | Attestation de solde de congé (one employee) | Congés | G1 | Now always French: the employee takes it outside. |
| 12 | Attestation de solde de congé (the other model, from the balances screen) | Congés › Soldes | G1 | Now always French (same paper as no. 11). |
| 13 | Congé paper of one request (demande) | Congés | G2 | Follows the language (unchanged). |
| 14 | Leave balance sheet of one employee | Congés | G2 | Follows the language (unchanged). |
| 15 | Soldes de congés de l'équipe (PDF + CSV) | Congés › Soldes | G2 | Translated (see the report agent's work below). |
| 16 | Livre de paie (PDF + Excel) | Clôture du mois | G1 | Now always French. |
| 17 | Totaux IRG / CNAS du mois | Clôture du mois | G1 | Now always French: handed to the accountant, copied on the G50 and the CNAS forms. |
| 18 | Bank and CCP payment lists | Clôture du mois | G1 | Now always French. |
| 18b | Cash and cheque lists (signed in the office) | Clôture du mois | G2 | Follow the language. |
| 19 | Payment file (CSV for the bank) | Clôture du mois | G1 | Already French. |
| 20 | Archive export (Excel) | Archive | G2 | Follows the language (unchanged). |
| 21 | Registre du personnel | Employés | G1 | Now always French. |
| 22 | Attestation de formation | Formation | G1 | Now French only (the second, Arabic page was removed): the employee takes it to another employer. |
| 23 | Fiche d'évaluation | Évaluation | G2 | Stays in the company: one page in the program's language. |
| 24 | Employee dossier (PDF) | Fiche employé | G2 | Translated. |
| 25 | The 17 Rapports reports (PDF + CSV), except CACOBATPH | Rapports | G2 | Translated. |
| 26 | CACOBATPH reports | Rapports | G1 | Kept French (they go to the CACOBATPH fund). |
| 27 | The 3 attendance reports (PDF) | Pointage › Rapports | G2 | Translated. |
| 28 | Loan and advance ledger of one employee (PDF) | Prêts & avances | G2 | Translated. |
| 29 | Loans month report (PDF + Excel) | Suivi prêts & avances | G2 | Follows the language (unchanged). |
| 30 | Performance report (PDF) | Évaluation | G2 | Arabic letters now print (font fixed). |
| 31 | Employee import template (Excel) | Employés › Importer | — | Not a paper. Its headers stay French and Arabic on purpose so the import reads either. |
| 32 | Employee export (Excel) | Employés › Exporter | — | Not a paper: same bilingual headers, so an export can be imported again. |
| 33 | Recovery code printout | First start / Paramètres | both | Both languages (owner, 2026-12-19): it is printed before a language is chosen. |
| 34 | Device report (pointeuse) | Pointeuse | — | Technical report for support, not a document. |
| 35 | Slowness diagnostic | Aide | — | Technical report for support, not a document. |

## Where the rule needed reading

The owner's rule of 2026-12-19 names the papers that leave the company. Five papers are not named in it and were placed by
the same rule: the leave-balance certificate, the training certificate and the IRG / CNAS totals leave (French); the leave
decision and the evaluation sheet stay (the program's language).
