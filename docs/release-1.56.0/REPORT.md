# OptiPaie PRO 1.56.0 — the server can only grant, never take away

**Status: built and verified locally, one local commit, NOT published.**

The rule of this release: a licence is verified once, at activation. After that the program never needs the server
again. A server error, a timeout, a restriction page, garbage, an empty answer or a deleted project all mean
"no new information". None of them can ever mean "licence invalid". The only way to stop a licence is a correctly
signed instruction that says so (status `revoked` or `suspended`), for that licence key and that PC.

## 1. Every place the program could lock itself

The 1.55.0 line numbers show where each defect was. The 1.56.0 line numbers show the fix.

| # | Where it decided "not valid" (1.55.0) | Could a server error, timeout, restriction, malformed or missing answer reach it? | 1.56.0 |
|---|---|---|---|
| 1 | `LicensingService.cs:188`, `254-280` (sync stored **any** signed answer), `375-397` (`ComputeState`: suspended, revoked, any other status → locked) | **Yes.** Any signed answer whose status was not `active` (`expired`, `pending`, empty) was stored and locked the PC. | **Fixed.** `LicensingService.cs:368` `MayReplace`: a signed answer replaces the held licence only if it grants at least as much, or if it is a signed stop for the same key and PC (`:377`). |
| 2 | Same path: a signed answer that grants **less** (Multi → Mono, fewer modules, an end date on a lifetime licence) was stored. `LicenseGate.cs:52` then forced 1 company; `ShellViewModel.cs:276/280` locked CNAS and attestations; `PayrollViewModel.cs:254/311` dropped loans and attendance. | **Yes.** The server could take permissions away. | **Fixed.** `GrantsAtLeast` (`:388`) compares end date (none is the widest), company scope and modules. The same rule covers module activation. |
| 3 | `App.xaml.cs:1018-1023` and `UpdateViewModel.cs:37`: a dismissed "mandatory" update **closed the program**, and « Plus tard » was disabled. | **Yes.** `version.json` on GitHub could stop every customer who could not download right away. | **Fixed.** The app never closes for an update. « Plus tard » is always available (`App.xaml.cs:1020`, `UpdateViewModel.cs:37/48`). |
| 4 | `LicensingService.cs:318-322`: an unreadable database copy (busy or locked for a moment) → "not activated". With the activation marker the app opens, but CNAS and attestations are locked and loans and attendance are dropped. | No, it is local. Still a self-lock. | **Fixed.** Three read tries, then the grant file, then the session's last licence (`:508-546`). |
| 5 | `LicensingService.cs:330-333` + `DpapiLocalCipher.cs:43`: the database copy is sealed for the **Windows user**. After an admin password reset or a rebuilt profile it no longer opens → "invalid". | No, it is local. Self-lock. | **Fixed.** A second copy, `licence.grant`, is sealed for the **machine** (`LicenseGrantFile.cs`). It sits in the data folder and, on a normal install, also in `C:\ProgramData\OptiPaie PRO`. Restoring an old backup or losing the database puts the licence back. |
| 6 | `WmiDeviceIdentity.cs:40` (+ `LicensingService.cs:411`): the PC id includes the PC name. **Renaming the PC**, replacing a part, or a failing hardware query → "licence for another device". | No, it is local. Self-lock. | **Fixed.** The grant, sealed on this Windows installation, keeps the id the licence was granted to (`ResolveBoundDeviceId`, `:678`). The seal cannot be opened on another PC, so copying the folder elsewhere still grants nothing. |
| 7 | `LicensingService.cs:270/282-309`: during a check, a save failure (read-only database) threw out of the check, and the button showed an error. | **Yes.** It was triggered by a correct answer meeting a read-only store. | **Fixed.** Saving never throws (`:469-503`). The session keeps the new grant in memory. |
| 8 | `LicensingService.cs:177-186` + `LicenseScopeChange.cs` (default branch): the button showed the **server's own words** ("Licence révoquée", "Clé invalide") for unsigned errors. | **Yes.** Nothing changed, but the customer was frightened. | **Fixed.** Every unsigned answer gives one calm sentence (`CalmNoNews`). Only a real signed stop says the licence was stopped. |

Checked and not defects:
- `AccessGate.cs:38` (Locked) and `App.xaml.cs:926/1039` (`MayOpen`) only act on the result of rows 1-8.
- The trial watchdog only applies to a PC that was never activated.
- An online-member PC uses `OnlineLicence`, which is always licensed.
- First activation shows the server's refusal, but nothing is held yet, so nothing is lost.
- The customer's own « Désactiver » button now also removes the grant copies.

Still true, by design, and only for licences **sold with an end date** (annual):
- The licence stops at its end date.
- The anti clock-rollback guard keeps the highest time ever seen, including the time inside a signed answer. Moving the PC clock 10 years forward would end an annual licence early.
- A lifetime licence has no end date, so neither point applies to it (case 10 below).

**Total: 8 places found, 8 fixed. 5 could be reached from the server (rows 1, 2, 3, 7, 8). 3 were local (rows 4, 5, 6).**

## 2. Eleven ways the server can fail — the program works in all of them

How it was run: `tests/OptiPaie.UiTests/Release156ServerFailureHarness.cs` ([Explicit]), on temporary data folders,
with a lifetime multi-company licence activated first. Each case opens the real program, runs a month through the
month-run service, prints a payslip (the real payslip document), and opens **every** section of the main window
(19/19). It also reads the licence card and presses « Vérifier la licence ».

The licence path is real end to end: the real HTTP client, then a local server that fails on purpose
(`tests/OptiPaie.Tests/FaultHttpServer.cs`), then the real verifier, the database, the grant file and the gates.

Full lines: `server-failures.txt`. Images: `img/<case>-main.png`, `-payroll.png`, `-cnas.png`, `-settings.png`, `-payslip.png`.

| # | Case | Result |
|---|---|---|
| 1 | No internet at all | works, 19/19 sections, month 3/3, "Sous licence — active" |
| 2 | The server name does not resolve | same |
| 3 | 403 | same |
| 4 | 500, then 503 | same |
| 5 | HTML restriction page (200, then 402) | same |
| 6 | Garbage, then data cut off mid-transfer | same |
| 7 | The server hangs forever | same. The program opened in about 0.1 s and the month and every section were done while the check was still waiting. The check gives up after 20 s. |
| 8 | The server answers after 60 s | same as 7 |
| 9 | The address belongs to someone else (a well-formed "revoked" signed with another key, then 404) | same, the stranger's signature is refused |
| 10 | PC clock 2 years back, then 10 years forward | same in both |
| 11 | Licence file read-only (attribute + a Windows "deny write"), and the data folder read-only | same |

In every case the « Vérifier la licence » button says only: *« La vérification n'a pas pu se faire pour le moment.
Votre licence reste valable, rien n'a changé. »* (in Arabic and French).

Unit proofs (in the normal suite) are in `tests/OptiPaie.Tests/ServerOnlyGrantsTests.cs`, 54 cases:
- 18 kinds of broken answer, 7 kinds of narrower signed answer, signed stop and undo, and the rule itself;
- the real HTTP client against 403/402/500/503/HTML/garbage/empty/cut-off, against an unresolvable name, against a server that hangs, and against a foreign server;
- an unreadable database, lost Windows-user keys, an old backup restored, a renamed PC, a read-only grant with a database that refuses writes, a fresh activation with nothing writable;
- the clock moved both ways;
- offline codes.

## 3. The escape hatch: activation with no server at all

**Where the server's signing key lives today:**
- Only as the secret `LICENSE_SIGNING_PRIVATE_KEY` inside the Supabase project (set 2026-08-05).
- A search of this PC for any file named like a signing key found none.
- The generator script printed it once at creation and told you to keep it in a password manager. I cannot see whether you did.
- **If it exists only in Supabase, it is a single point of failure.** Supabase never shows a secret again, so it cannot be backed up from there.

**What 1.56.0 adds so the business no longer depends on it:**
- A second, independent **offline key**, created on this PC by the desktop admin. Its private half was never displayed.
- It is sealed for your Windows account in `%AppData%\OptiPaie PRO Admin\offline-signing-key.sealed`.
- Its public half is built into the program (`LicensingConfig.cs`) and the admin. It can only *check* a code.
- No private key is in the repository, the docs or any message.
- **Backups:** desktop admin → login window → « Codes hors ligne (sans serveur) » → « Sauvegarder la clé ».
  - Each backup is locked with a passphrase you choose. Write it on paper, kept apart from the backups.
  - Put one copy on a USB stick kept at home, and one on a second USB stick or your personal cloud drive.
  - « Restaurer une sauvegarde » puts the key on a new PC.
- **Making a code:**
  - In the admin: same window → « Faire un code ».
  - From a command line: `"OptiPaie PRO Admin.exe" --offline-code <ID> "<Société>" mono|multi lifetime|months:12 <fichier>`.
  - Neither needs a server or a sign-in.
- **The customer side:** activation screen → « Pas d'Internet ? Activer avec un code hors ligne ».
  - The customer reads the PC identifier on screen and sends it to you.
  - The customer pastes the code you send back.
  - The code is checked on the PC. An offline licence never contacts any server.

**Proof (real program, no server reachable):**
- A copy of the 1.56.0 program was given an empty data folder, and **every** server address (licence, online, account, updates) was replaced by a name that cannot exist (`*.invalid`).
- Driven only through accessibility, by the sandbox's process id:
  - the activation screen showed the PC identifier;
  - the admin's offline tool made a 663-character code for it;
  - the code was pasted and « Créer mon compte et activer » pressed;
  - the log says *"Offline activation code accepted (no server involved)"*;
  - recovery-code screen, first company, then the **main window**.
- Then, on that folder, with the program's real keys: month 3/3, payslip printed, 19/19 sections open.
  - Licence `OFF-****`: lifetime, multi-company, 10 modules.
  - Image: `img/p3-offline-activated-*.png`.

### If your server vanishes completely — what to do

1. **Nothing, for your existing customers.** Every program already activated keeps working as it is, forever, with no
   server. Do not ask them to do anything.
2. **To sell to a new customer:** they install the program as usual and open « Pas d'Internet ? Activer avec un code
   hors ligne ». They send you the identifier shown on their screen (by WhatsApp, SMS or email).
3. **On your PC:** open the OptiPaie PRO Admin program. On its first window press « Codes hors ligne (sans serveur) ».
   Type the identifier and the company name, choose one or several companies and "À vie", then press « Générer le code ».
4. **Send the code back.** The customer pastes it and presses the activation button. Done — no internet needed on either side.
5. **A customer changes PC or reinstalls Windows:** same as steps 2 to 4 for the new PC.
6. **Your own PC dies:** install OptiPaie PRO Admin on another PC. In the same window press « Restaurer une sauvegarde »,
   choose one of your two backup copies and type your passphrase. You can make codes again at once.
7. **Keep the two backups and the paper passphrase in two different places.** They are the only thing you must never lose.
8. **When you want a server again,** create a new one and keep selling as before. Customers activated with codes keep working.

## 4. The online feature cannot hurt anyone else

- **Separate failure handling.**
  - The online code (`OnlineHost`, `OnlineMember`, `OnlineServer`) has no reference to the licensing service.
  - It only *reads* the licence key and PC id to identify itself.
  - It has its own HTTP client and its own error handling. No online failure can reach a licence decision.
- **Option OFF → no online call.** Part 4a, counted by the server, over a whole session (open, licence check, the online part started as at startup, a month, a payslip, every section including the users screen):
  - `/functions/v1/validate x1`, which is the licence check;
  - **0** calls caused by the online feature.
- **Option ON, online server broken completely.** Part 4b:
  - Setup: two online users turned on while the server was fine. Then the server process was killed and its address answered only a restriction page; the licence server answered 403 too.
  - Result: the office PC sees "no connection" and its online users stop syncing. Both are still listed (2/2).
  - The licence is unchanged (lifetime, multi).
  - Employees 3 → 3, payslips 3 → 6: a new month was run, nothing was lost.
  - Every section opens (19/19).

## 5. Revocation stays possible, but only properly

- A licence stops **only** on a correctly signed answer with status `revoked` or `suspended` that names the same licence key and the same PC.
- Unit proofs, part 1 and `G4`:
  - these do **not** stop it: unsigned "revoked", "revoked" signed by a stranger, "revoked" for another PC, another product or another key, a revocation cut off mid-transfer, the error codes `revoked` and `suspended` without a token, `null`, a timeout, and every HTTP error;
  - a correctly signed stop **does** stop it, and survives a restart;
  - a later signed `active` answer lifts it.
- The owner revokes exactly as before, in the admin (status → revoked). The PC applies it at its next successful check.

## 6. Warn me, never the customer

- **Supabase** emails the organisation owner (your Supabase account address) before restricting a Free-plan project:
  - a warning near a limit;
  - a grace-period notice;
  - when restricted, requests get `402`.
- **New: `.github/workflows/server-health.yml`.**
  - Once a day GitHub asks the licence server about an obviously fake key and checks that `version.json` is reachable.
  - A healthy server answers `404 {"error":"invalid_key"}`. That was tested against the live server today.
  - Anything else fails the job, and **GitHub emails you**. No panel to open, and nothing reaches any customer.
  - It starts working once this commit is pushed (not done — nothing is published).
- **If the auto-update stops working:** nothing locks. The update check is a background check whose failure is only logged. Since 1.56.0 even a "mandatory" update can be postponed forever. A PC that never receives an update keeps working forever.

## 7. Build, verify, stage

- **Version:** 1.56.0. The installed program reports `1.56.0+<commit>`.
- **Installer** (local only, NOT published): `installer\output\OptiPaie PRO Setup.exe`, about 152 MB, plus `OptiPaie PRO.msi` and `OptiPaie PRO Update.exe`. It is built from this very commit, so its checksums cannot be written inside the commit; they are given in the staging message.
  The release guard passed: every payload is embedded and nothing is downloaded, so it installs fully offline.
- **Test suite:** 2 175 passed, 0 failed. That is 2 146 core tests plus 29 window and render tests (one explicit harness skipped by design). It includes the 54 new server-failure tests in `ServerOnlyGrantsTests`.
- **Clean build:** 0 errors (solution Debug and the installer's Release build).
- **The 22 reference payslips, with the online option off:** the fingerprint `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04` is unchanged (`docs/legal-deductions/recompute-156final.txt`).

Every check below ran on the program unpacked from **this** MSI:
- **Nine upgrade paths** (1.44.0 → 1.48.0 databases): all nine opened and migrated to schema 51 with 36 payslips each. 0 lost, 0 changed, and the money totals are identical (120 000 → 120 000).
- **Money balance:** identical to 1.54.0 / 1.55.0. GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0.00.
- **Same month on two copies:** byte-identical to each other and to 1.54.0 / 1.55.0 (18 succeeded, 2 skipped, 0 failed; gross 1 066 000.00, net 820 215.71).
- **Activation with no server, on this installer's program:**
  - a fresh install that had never been online, with every server address pointing at names that cannot exist;
  - the « Pas d'Internet ? » link was used, then a code made by the owner's offline tool;
  - the log says "Offline activation code accepted (no server involved).";
  - then the recovery code, the company, and the main window. Part 3 above re-opened that same install: month run, payslip, every section open.
- **One honest note on the proof runs:** one run of the 14-case proof stopped once inside case 11, after its first image. A later run of case 11 alone passed, and so did a later full run (all 14). That full run also counted the test's waits that hit a 5-second limit, and found 0. It could not be reproduced. No customer-side cause was found.
- **Images:** this PC's device id is masked in every image (the repository is public).
- **Not done (on purpose):** nothing pushed, nothing published, `version.json` not changed. The daily server check starts only once you push.
