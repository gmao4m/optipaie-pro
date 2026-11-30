# Walking through the real program like an HR manager

**Version:** OptiPaie PRO 1.45.3, the installed build, copied into a separate folder.
**Data:** the program's own demo company "SARL Atlas Industrie" (20 employees) plus 10 demo employees I added. Total 30, then 31 after the new hire.

**How the copy was isolated:**
- The data folder was set to a scratch directory.
- The licence and update addresses were blanked, so the copy could not reach the server.
- The live database at `%AppData%\OptiPaie DZ` was never opened by the program.
- The licence row was copied from a *copy* of the live database, so the copy would open licensed.

**How I clicked:** through Windows' accessibility interface, which presses the same buttons a mouse does. Screenshots are in `../screens/`.

## How I count clicks and seconds

- **A click** is one press of a button, menu item, list row or confirmation box. Choosing an item in a drop-down is 2 clicks: open the list, then pick.
- **Typing** is counted separately, in characters.
- **Seconds are estimated, not timed with a stopwatch**, because the clicks were driven by a script. I used the usual office-work rule of thumb, then added the waits I measured:
  - about 2 s per click (find the button, move, click);
  - about 0.3 s per typed character;
  - about 1 s to read a confirmation box.
- **Measured waits:**
  - program start: about 12 s;
  - opening a screen: under 1 s;
  - computing the month's payroll for 30 people: about 3 s.

## The 10 tasks

| # | Task | Path in the program | Clicks | Typing | Est. time | Verdict |
|---|---|---|---|---|---|---|
| 1 | Today's attendance for 30 | Gestion du pointage. The list already shows all 30 "Présent". | **1** | 0 | ~3 s | Fast, but **nothing is saved**. The database holds 0 records for the day. At month end the review flags the people you never touched as "Aucune présence saisie — mois complet supposé". |
| 2 | Approve one leave | Gestion des congés → row "⋯" → Accepter → Windows box "Oui" | **4** | 0 | ~9 s | Over 3 clicks. The "⋯" menu has 10 entries, and "Accepter" is the 2nd. |
| 3 | Give an advance | Prêts & avances → Nouveau prêt → Employé (2) → Type (2) → Montant → Mensualité → Premier prélèvement month (2) + year (2) → Enregistrer | **~12** | 2 amounts (~10 chars) | ~30 s | An advance is treated as a loan. There is no one-line "acompte sur salaire" form. |
| 4 | Full monthly payroll | Paie → Traiter tout le mois → Lancer le traitement | **3** | 0 | ~10 s | Fast, but **10 of 30 employees were skipped** ("Ignorés": no contract covering the month). The only sign is a count. |
| 5 | Print one payslip | Archive → row "⋯" → Imprimer le bulletin → Windows print box "Imprimer" | **4** | 0 | ~10 s | Acceptable. |
| 6 | Print all payslips | Paie → Traiter tout le mois → Lancer → Exporter tous les PDF → Windows "Enregistrer" → PDF viewer → Print → Print | **~8** | a file name | ~30 s | **No "print all" button.** You save one combined PDF, then print it from another program. |
| 7 | Attestation de travail | Attestations & certificats → Nouvelle attestation → Employé (2) → Type (2) → Objet → Enregistrer → row "⋯" → Exporter PDF → Enregistrer → viewer → Print | **~11** | the purpose (~25 chars) | ~35 s | **No print button.** PDF export only. "Responsable" and "Lieu" are not pre-filled from the company file. |
| 8 | Monthly declarations | Déclarations CNAS → DAC → Exporter PDF → Enregistrer | **4** | a file name | ~12 s, plus retyping on the CNAS portal | The program says itself "Récap à recopier sur le portail CNAS — saisie manuelle": no file to upload. **No G50 (IRG) at all.** |
| 9 | New employee, zero to ready-for-payroll | Employés → Nouvel employé → 4 fields → Enregistrer → OK → Contrats → row "⋯" → Activer le contrat → Oui | **~12** | ~40 chars minimum | ~50 s | **Two screens for one job.** Saving creates only a "contrat provisoire". Until someone activates it in Contrats, payroll **silently skips** the new hire (batch went 31 / 20 ready / 11 blocked, then 21 / 10 after activation). |
| 10 | Leave days left | Rapports → report list → Passif de congés | **3** | 0 | ~8 s | It works for everyone at once: TOUATI 30 − 4 = 26, correct. **But the leave screen itself shows "Disponible 0"** for an employee who has no request yet (screenshot 95). The real figure is 30. |

**Defects by the brief's rule (more than 3 clicks for a daily task):**
- **Task 2:** approving leave takes 4 clicks.
- **Task 3:** an advance takes about 12.
- **Task 7:** an attestation takes about 11.
- Tasks 6, 8 and 9 are monthly, not daily, but each one hands part of the work to another program or another screen.

## Friction log (in the order I met it)

1. **First start, before any screen.**
   - The program asks for an owner account: e-mail, company, password and confirmation.
   - Then it shows a recovery code with a checkbox you must tick.
   - Fine for security, but it opens on a blank wall, with no "try with demo data" path.
2. **Dashboard: "Présents aujourd'hui 0 — Aucune présence saisie aujourd'hui".** One click away, the attendance screen says "Présents 30". The two screens disagree about the same day.
3. **Dashboard: "Masse salariale (base) 1 668 000 DA".** It counts base salaries only, not gross pay or employer cost. A manager will read it as the payroll cost.
4. **Attendance.**
   - The statuses are P / A / C / ½, plus a "…" for J / R / M.
   - There is no sick status on the daily screen, and no hours or overtime entry.
   - A worker on a rest day or a holiday cannot be recorded there: the screen shows "Jour de repos — rien à saisir".
5. **Leave approval.** It goes through a 10-item menu, then a grey Windows box. The pending leave shows on the dashboard, but I did not measure approving from there.
6. **Leave types.**
   - Maternity is labelled **"Payé (employeur)"** over 71 working days. In Algeria maternity is 14 weeks and paid by the CNAS.
   - Sick leave also says "Payé (employeur)".
7. **Leave balance card.**
   - It reads "droit annuel 30 jours" for the selected request's employee.
   - Filtered on an employee with no request, it shows **0 available** in green, plus "Sélectionnez une demande pour voir le solde". The 0 is wrong.
8. **New-leave form.** It shows the balance only after you choose the employee ("Solde 30 → 29"). This is the best place the program shows a balance, and you only see it when you are creating a request.
9. **Payroll batch.**
   - "Ignorés 10" with the reason "Aucun contrat couvrant ce mois". The 10 employees I created through the program's own employee service had no contract, and nothing in the employee screen warned me.
   - **The single-employee Paie screen still computes and lets you "Enregistrer la paie" for those same blocked employees.** The two payroll screens disagree on who can be paid.
10. **Print all.** The batch "Exporter tous les PDF" opens a Save box, then the PDF opens in whatever viewer Windows has. There is no direct print.
11. **The payslip** (screenshot 45).
    - The columns are Libellé / Base / Taux / Gain / Retenue, with no rubric code.
    - The IRG line shows "barème" in place of a rate.
    - There is no employer-contribution line and no year-to-date figures.
    - No leave line, even when the employee took leave.
12. **Attestations.**
    - Export to PDF only; to print you leave the program.
    - The ATS form leaves "Responsable (gérant)" and "Lieu (ville)" empty although the company file exists.
13. **DAC.**
    - It is a recap to retype on the CNAS portal.
    - It shows an internal "écart patronal 5 915 DA" (26 % configured against 25.5 %) with "— à confirmer". A customer will read that as "the program is not sure".
14. **New employee.**
    - The form has 33 input controls.
    - The saved-message tells you to go to another module ("Ouvrez le module Contrats pour compléter et activer").
    - The employee is not payroll-ready until you do.
15. **Users.**
    - The program forces an owner account at first start, yet "Utilisateurs & accès" shows "0 utilisateur(s)" and "Exiger une connexion au démarrage" unticked.
    - That is two notions of "account" that a business owner cannot tell apart.
16. **Settings.**
    - The licence card's "Client" row shows a code that starts with "PAY-" and looks like a licence key. I checked: it is not the key, it is the customer name as typed on the licence server. A customer will still think their key is on display.
    - The device ID is shown in clear. The licence key itself is masked.
17. **Recruitment** opens on two empty panels, "Postes" and "Candidats", with no hint of what to do first.
18. **Reports.** There are 8 reports: effectif, mouvements, présence, passif de congés, encours des prêts, formation, matériel, recrutement. Missing:
    - no livre de paie / journal de paie;
    - no état des virements / bank list;
    - no IRG summary;
    - no masse salariale by month;
    - no employer cost.

## A note on what is NOT a product defect

The names of the 10 employees I added show "Opï¿½rateur machine" in the reports screen. That comes from **my** seeding script, which was read with the wrong text encoding. It is not the program's fault, and it is not counted anywhere in this study.
