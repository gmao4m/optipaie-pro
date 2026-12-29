# Every refusal an online user can meet in 1.69.0

Found with `grep "new SectionBusyException(SectionBusyReason."` over `src/` plus the account rules of `UserService.cs`.
Each one is either removed or justified in one sentence.

## Removed

| Refusal (what he saw) | Where | What 1.69.0 does |
|---|---|---|
| « X travaille dans cette partie, réessayez » (`OtherUser`) — online user | `OnlineMember.BeforeWrite` | **Removed.** He saves; two people on different fields both keep their work, the same money field waits for the owner's decision. |
| The same, on the office's PC | `OnlineHost.BeforeWrite` | **Removed.** |
| The screen reloading while somebody else was in the same section | `OnlineUi.IsLocked` | **Removed.** Now that both can type, the screen follows the others only while nobody types on this PC. |
| « Pas de connexion avec le PC de l'administrateur… rien n'est enregistré » (`NoConnection`), « Ajout seulement » (`AddOnly`), « Données rafraîchies » (`DataRefreshed`), « Inconnu » (`Unknown`), « Refusé » (`Refused`) | `OnlineMember.Send` / `Leave` (old 1.54–1.66 path) | **No longer reachable.** `OnlineMember` is an `IChangeLogGate`, so every save goes into his own change log inside the same transaction (`UnitOfWork.cs:146`). The office being closed or his internet being down changes nothing on his screen. The old path is kept only for a 1.66 PC that talks to a 1.69 office. |
| Modifying or deleting something that already existed, with the office closed | the same old path | **Removed** by the change log: create, modify and delete all work offline. |

## Kept, with the reason

| Refusal | Where | Why it stays (one sentence) |
|---|---|---|
| « Le mois est en cours de calcul » (`PayrollRunning`) | `OnlineMember.BeforeWrite`, `OnlineHost` | It lasts only the seconds the month is being calculated, and writing that month's attendance during the run would make the payslips disagree with the attendance. |
| « Ce mois est tenu par … » (`MonthLease`) | `MonthLeases.cs` | Two PCs must never each make a different payroll of the same month while they cannot see each other; everything else in the month stays open. |
| « L'abonnement est terminé » / « Plus de place » (`Ended`, `NoPlace`) | `OnlineMember.BeforeWrite` | A paid seat that ended stops only NEW entry; everything already typed still leaves and arrives (proof P13, T7). |
| « Version différente » (`OtherVersion`) | `MemberSync.ImportReceipt` | Only for a USB receipt from a version too old to read: nothing is written, nothing is lost, the save stays waiting. A different version over the internet never stops a save. |
| « Les comptes se changent avec le bureau en ligne » (`UsersOnline`) | `MemberSync.Record` | An account carries a password and a paid online seat, and the owner-only rule for administrators can only be checked with the office reachable. |
| « Seul le propriétaire peut créer / élever un administrateur » (`User_AdminOwnerOnly`) | `UserService.Create/Update` | **The one guard the brief keeps**: a clerk may fix a colleague's login but may not hand himself the company. |
| « Vous ne pouvez pas modifier votre propre rôle » (`User_SelfRoleChange`) | `UserService.Update` | The same guard seen from the other side: without it, a user could make himself administrator. |
| « Au moins un administrateur actif est requis » (`User_LastAdmin`) | `UserService.Update` | Without it a company could lock itself out of its own program. |
| A section his role does not open (`AccessDenied`) | `AccessPolicy` | Only if the owner gave him a smaller role; the default role of a new user on the owner's PC is Administrateur, which opens all 19 sections. |
| Seats, licence, adding or removing an online user | `OnlineHost` | They need the server by nature (they spend or change a paid seat); each says what to do in one sentence. |
| Restoring from the 30-day bin | `EmployeeBin` | The bin lives on the owner's PC: a member's deletion is restored there, then travels back like any save. |

## Account management (brief 1.4)

- A user with the Administrateur role, online or not, may create accounts, change names, roles (except to Administrateur),
  departments, reset passwords and switch accounts off.
- New in 1.69.0: in « Utilisateurs », the button **« Donner ce rôle »** applies the role chosen in the list to the selected
  account. Before, a role could be chosen only when the account was created.
- Only the owner's own account can make somebody Administrateur.
