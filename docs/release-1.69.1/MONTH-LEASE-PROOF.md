# 1.69.1 — the month's payroll on an online PC, with the administrator's program closed

Run on 2026-12-30, on two real computers through the live server:

- **Office**: this PC (SURFACE, Windows 11).
- **Nadia's PC**: a Windows machine in a Microsoft data centre (runnervm8z2it, Windows Server 2025, public address 20.163.x.x), sharing nothing with the office but the server.
- **Karim's PC**: a second online PC, on the office machine in its own folder, opened only once the office program was closed.

Both online PCs are the program itself (`CompositionRoot.Build` on their own folder, joined with their code as the welcome screen joins), not a stand-in.

Test: `tests/OptiPaie.UiTests/OnlineMonthTwoMachines.cs` (OfficeMonth + PersonMonth).

## The defect found first (in the published 1.69.0)

When the administrator handed a month to an online user (« Confier ce mois »), the online user's PC never learned it. It kept refusing that month and naming « le PC de l'administrateur ».

The cause: the PC's program never asked the server who holds a month. Only the tests did that, by hand.

Fixed in 1.69.1:

- **The office tells the PCs at once.** It sends a `lease` message to the online PCs on the line after it hands a month over or takes it back.
- **The PC asks the server on a refusal.** When its last answer says no, it asks the server first (6 s at most) before refusing.
- **The PC keeps last month and this month up to date.** It asks once an hour while connected, so the answer holds offline.
- **Test:** `A_month_handed_over_is_known_on_his_PC_without_anyone_asking_the_server_by_hand` failed on 1.69.0 and passes on 1.69.1.

## The company

6 employees with an active CDI contract, paid by bank (2), CCP (2), cash (1) and cheque (1). Their base salaries are 40 000 to 120 000 DA.

## What happened, in order

| Step | Where | Result |
|---|---|---|
| December 2026 handed to Nadia for 72 h | office | the office itself now refused: « La paie de ce mois est confiée à Nadia… » |
| Office program closed | office | office: 0 payroll, 0 payslips |
| **Month run** | Nadia's PC, office closed | 6 payslips, 0 skipped, 0 failed, in 388 ms |
| **Month close: journal** | Nadia's PC | 6 payslips; gross 452 000,00; CNAS 9 % 40 680,00; employer CNAS 117 520,00; taxable 411 320,00; IRG 66 069,90; net 345 250,10; 0 problems |
| **Month close: IRG/CNAS totals** | Nadia's PC | IRG 66 069,90; DAC base 452 000,00; CNAS 40 680,00 + 117 520,00; 0 problems |
| **Month close: payment lists** | Nadia's PC | bank 2 = 147 384,00; CCP 2 = 93 123,10; cash 1 = 34 128,00; cheque 1 = 70 615,00; total 345 250,10 = the payslips' net; 0 problems |
| **Payslips printed** | Nadia's PC | one PDF, 6 payslips, 6 pages, 443 290 bytes, 0 failed, every employee's name in it, in 1 062 ms |
| **Karim's PC runs December** (no lease, office closed) | Karim's PC | **refused**: « La paie de ce mois est confiée à Nadia. Rien n'a été enregistré : demandez à l'administrateur de vous confier le mois, ou de le reprendre. » 0 payroll, 0 payslips, 0 saves to send |
| Office program opened | office | Nadia's month arrived in 1,3 s: **exactly 1 payroll**, 6 payslips, gross 452 000,00, net 345 250,10 (the very figures Nadia's PC printed); 0 refused |
| Karim's PC again (office open) | Karim's PC | refused again, same sentence |
| Office takes December back | office | the office may calculate it again; still 1 payroll, 6 payslips |
| End | Nadia's PC | 1 payroll, 6 payslips, gross 452 000,00, net 345 250,10; 0 waiting |

**Durations:**
- office side: 6 min 20 s;
- Nadia's PC: 4 min 45 s, plus its start-up on the runner.

## Licences

- **Before:** 875 licences, 7 activation keys, 0 test licences.
- **During:** one test licence « TEST CLAUDE 1.69.1 (a supprimer) », with 3 online places and one test office device.
- **After:** the test licence was deleted. 875 licences, 7 keys, 0 test licences, 0 test devices, 5 workspaces as before, 0 changes, 0 leases.
- **Private proof repository:** its temporary release, workflow run and workflow file were deleted.
