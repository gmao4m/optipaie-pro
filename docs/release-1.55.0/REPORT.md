# OptiPaie PRO 1.55.0: the online option, sold per user and per year

The program and everything offline stay lifetime and free, as sold. The administrator's PC is always free and never
counted. Every additional online user: 1 500 DZD per year.

1. **What one online user really costs you per month, at today's prices:** 8 to 37 DZD in normal use (about 100
   saves a day), so your 22 DZD is right. A heavy user (one save a minute, 8 hours a day, every working day) costs 58 to
   169 DZD at the square rate, or 32 to 92 DZD at the official rate. The amount grows with the number of online users
   in the company. **So yes: with 3 or more heavy users it passes 125 DZD at the square rate** (part 5). You pay these
   amounts only above the quota your Supabase plan includes, which all your customers share.
2. **Proof:** the five steps you asked for pass, locally and on your real server (17 of 17 online tests). The 22
   reference payslips keep the same fingerprint with the option off.
3. **Published on 2026-12-07 and served** (part 7). The desktop admin's « Générer la clé » was pressed end to end on
   2026-12-07 (part 8).

## 1. The number comes from the key, not from the code

- **The key carries the number and the length.** A key is made for N online users for M months (12 by default), in
  either admin console (desktop: licence → card « Utilisateurs en ligne »; web: « Clés d'activation de module »). Both
  call one server function, `generate_online_key`. How to sell it: [ADMIN.md](ADMIN.md).
- **No number in the program.** The limit of three users written in 1.54.0 is gone, from the program and from the
  server. The server reads the number from the licence (`license_modules.seats`) and enforces it twice: it refuses to
  add one user too many (`too_many_users`), and it refuses to serve a user beyond the number.
- **The administrator's PC is never counted.** Only switched-on online users take a place.
- **Entering a key** (« Renouveler ou ajouter des places »): the months are **added** to the running end date (a key
  entered 30 days early loses nothing), or start today once it has ended. The end is the whole of that day in Algiers.

## 2. The users screen: one line

![Users screen](img/users-seats-fr.png)

« Utilisateurs en ligne : 2 sur 3 · jusqu'au 05/12/2027 » (Arabic: [users-seats-ar.png](img/users-seats-ar.png)).
When every place is taken, one sentence: « Toutes les places en ligne de votre abonnement sont prises. Pour ajouter
quelqu'un, demandez une clé avec plus de places, ou retirez l'accès d'un autre utilisateur. » The button
« Renouveler ou ajouter des places » appears only when it is useful: places all taken, 30 days before the end, or ended.
Switching a user off frees the place at once.

## 3. The renewal reminder, and after the end

| When | What the administrator sees (top of the main screen) |
|---|---|
| More than 30 days before | nothing |
| 30 days before | « L'abonnement en ligne se termine le 30/12/2026. » ([main-25-days-before.png](img/main-25-days-before.png)) |
| 7 days before | the same line, in gold and bold ([main-1-day-before-fr.png](img/main-1-day-before-fr.png), [ar](img/main-1-day-before-ar.png)) |
| After the end | « Abonnement en ligne terminé : renouvelez-le dans « Utilisateurs ». » ([main-after-end.png](img/main-after-end.png)) |

After the end the online users stop syncing and read one calm sentence: « L'abonnement en ligne de l'entreprise est
terminé : vous pouvez consulter et imprimer. Demandez à l'administrateur de le renouveler. » They keep reading and printing
what they have.

**The administrator keeps working, offline, forever.** Proved on screen with the server switched off after the end
(`img/after-end-*.png`): every one of the 18 sections opens ([after-end-sections.txt](img/after-end-sections.txt)), a
new employee is created, a December payslip is calculated, saved and rendered as it prints
([payslip-after-end.png](img/payslip-after-end.png), the same layout as [before](img/payslip-before-end.png)). Nothing
is locked, hidden or lost. The users screen then reads « Utilisateurs en ligne : 2 sur 3 · abonnement terminé »
([users-after-end.png](img/users-after-end.png)).

**A new key extends:** nothing is downloaded again, nothing is lost, nobody joins again.

## 4. The proof

Each step is an automated test (`tests/OptiPaie.Tests/OnlineSeatsTests.cs`). It runs against the local copy of the
server code and, with the same lines, against your real Supabase project (`real-server-run.txt`).

| Step asked | Result, local | Result, real server |
|---|---|---|
| 1. Key for 2 users: the 3rd is refused with a clear sentence | passed; refused on this PC **and** by the server (`too_many_users`) | passed |
| 2. Key for 5 users: 5 join and all 5 work | passed: 5 joined, each saved, every PC has all five saves | passed (1 min 14 s) |
| 3. One switched off, another on: the place moves, no new code | passed: nobody else gets a new code | passed |
| 4. End tomorrow: reminder, then the end; the administrator loses nothing | passed; after the end the administrator saves in 11 sections, every row is still there | passed; the online user knew it **2,3 s** after the office's check |
| 5. A renewal key: everything resumes, no rejoin | passed: same PC, same code; ended → 12 months from today; early renewal → months added (+24 months) | passed |
| Renewed for fewer users | passed: the last one added waits with one sentence, and goes on by himself when a place is freed | passed |
| 6. The 22 payslips, option off | see the checks at the end: same fingerprint | — |

The administrator's screens after the end, offline, are in part 3.

All 17 online tests pass on both servers. Locally they passed in one run. On the real server the first full run passed
13. The 4 failures came from three faults in my test harness, one Supabase management-API hiccup, and one real fault in
the program. The real fault: the « ended » sentence could be cut off (fixed, part 6). The 4 then passed again.

## 5. What one online user really costs you

**Your figure of about 22 DZD per user per month is right for normal use.** Heavy use can pass 125 DZD at the square
rate. The details follow.

**Prices used** (Supabase pricing page, read 2026-12-05):
- Realtime messages: 5 million a month included in Pro (2 million in Free), then 2,50 $ per million.
- Function calls: 2 million included in Pro (500 000 in Free), then 2 $ per million.
- Connections: 500 at once included in Pro (200 in Free).
- Supabase counts a broadcast as one message sent plus one per PC that receives it.

**Dollar rates** (2026-12-04/05): official 138,29 DA, square about 254 DA. One million messages = 346 DA (official) /
635 DA (square).

**Measured on the real server** (`real-server-run.txt`; each save followed by a change of screen):

| Company with | Messages per save (all PCs together) | Function calls per save |
|---|---|---|
| 1 online user | 8,3 | 0 |
| 3 online users | 19,2 | 0 |
| 5 online users | 24,8 | 0 |

A save travels to every connected PC, so a save costs more when there are more online users. The quiet day (connection
kept open, nobody typing) is about 2 640 messages and 1 500 calls per online user per month (measured in 1.54.0).

**Cost per online user per month, above what the plan includes** (8 hours a day, 22 days):

| Use | Company with | Messages / user / month | DA official | DA square |
|---|---|---|---|---|
| normal: 100 saves a day | 1 online user | 20 900 | 8 | 14 |
| normal: 100 saves a day | 3 online users | 44 900 | 16 | 29 |
| normal: 100 saves a day | 5 online users | 57 200 | 20 | 37 |
| busy: 300 saves a day | 3 online users | 129 400 | 45 | 83 |
| busy: 300 saves a day | 5 online users | 166 300 | 58 | 106 |
| **heavy: one save a minute, all day** | 1 online user | 90 300 | 32 | 58 |
| **heavy: one save a minute, all day** | 3 online users | 205 400 | 71 | **131** |
| **heavy: one save a minute, all day** | 5 online users | 264 500 | 92 | **169** |
| extreme: one save every 30 s, all day | 5 online users | 526 400 | 182 | 335 |

**Yes, it can approach and pass 125 DZD per user per month.** At the square rate it happens when every online user of a
company with 3 or more saves about once a minute for 8 hours, every working day. That is about 460 saves a day each with
3 users, and 350 with 5. At the official rate it takes about twice as much. Normal HR work (tens to a hundred saves a
day) stays between 8 and 37 DA.

**What softens it:**
- These amounts are paid only above the included quota, and all your customers share one quota. Pro includes 5 million
  messages: about 240 online users at normal use, or about 20 at the heavy level, before the first extra dollar.
- On the Free plan nothing is billed. Above 2 million messages a month you must move to Pro: 25 $ a month, which is
  3 457 DA official or 6 350 DA square, shared by all customers.
- **Your organisation is on the Free plan** (checked 2026-12-07: the server refuses Pro-only features with « requires the
  Pro, Team, or Enterprise organization plan », and it has no daily backups). See « The server plan » below.

**If you want the heavy case below 125 DA:** the fan-out (24,8 messages per save with 5 users) can be cut. A save
currently sends the new state to every PC as well as the change itself. Sending only one of the two should bring 5 users to
about 15 messages per save (an estimate, not measured). I did not change it in this version: it touches the exchange between the PCs that the
whole proof rests on, and nothing in normal use needs it.

## The server plan (checked 2026-12-07)

**Free.** Read from the server itself: custom domains and vanity subdomains are refused as Pro-only, there are no
daily backups (Pro has them), and no point-in-time recovery.

**What Free carries per month, for all your customers together** (Supabase billing page and Realtime limits page):

| Limit | Free | Online users it carries (measured cost) |
|---|---|---|
| Realtime messages | 2 million a month | about 95 at normal use with one online user per company; about 35 to 45 when companies have 3 to 5; 7 to 20 at the heavy level |
| PCs connected at the same moment | 200 | every online PC **and** every office PC with the option on holds one while open |
| Function calls | 500 000 a month | about 330 online users (the 93 licences' checks use some too) |
| Messages per second | 100 | far above normal use |

**At the limit, Free never bills you. It restricts.** Supabase's billing FAQ: you are notified, then after a grace
period « service restrictions will apply », which can mean pausing projects, read-only databases, or « a 402 status
code for all API requests ». **The restriction applies to every project of the organisation, so it hits the licence
checks of all your customers too, not only the online sync.** The 200-connection ceiling is immediate: the 201st PC is
refused (« too_many_connections »). A Free project is also paused after a week without activity (not a risk while your
customers' checks keep it busy).

**On Pro (25 $ a month):** 5 million messages, 500 connections, 2 million calls, never paused, daily backups. With the
spend cap on (the default), the same restriction happens above Pro's quota instead of a bill; with it off, the
extra is billed at the prices in part 5.

**One line:** move to Pro before you sell the first online key, because on Free a single heavy month can restrict
the licence checks of every customer, not only the online users. That is your payment decision; nothing was changed.

## 6. On the real server

**Deployed on 2026-12-05** (details and how to go back: [DEPLOY.md](DEPLOY.md)):
1. The database part `0009_online_seats.sql` went in first.
2. Then `activate-module` version 6 and `online` version 2. `validate` and `activate` are unchanged.

Before deploying, the live code was downloaded and compared with the saved version 5: identical. The exact deployed code
is in `backend/supabase/deployed-snapshots/2026-12-05-v6-live/`.

After the proof:
- The test licence was deleted with every line it left (keys, module, devices, journal, online copy): 0 test rows,
  0 online rows.
- Licences you sold: 93 active before and after; 92 devices, the same as after the 1.54.0 deployment.
- The 13 customer validations logged during the day all answered « ok ».

**Fixed on the way, found by the real server:**
- The « ended » sentence could be lost. When the office's PC opens its connection it looks at the mailbox a second time;
  that second look left the users' channels one second before the sentence was sent. A notice in progress can no longer
  be cut, and it is sent again if the line was replaced meanwhile.
- Closing the program: « bye » could be overtaken by an older state message, and the other PC briefly showed a name
  instead of « no connection ».
- A save could make the other online users look out of date for up to 10 s (« Données en cours d'actualisation »).
  This was already in 1.54.0, three runs out of four.

## Not done, and why

- **No « more places, same end date » key.** Every key adds at least one month. To add places in the middle of a year,
  make a key with the new total and the months you choose to charge (ADMIN.md).
- **The message fan-out was not reduced** (part 5): left for a later version if the heavy case worries you.

## Checks on the final installer

| Check | Result |
|---|---|
| Test suite | **2 093 passed, 0 failed** (2 088 before + 5 new). Interface: 29 passed, 1 skipped (the same) |
| Online tests on the real server | 17 of 17 (part 4, `real-server-run.txt`) |
| Clean build | 0 errors, the same 5 warnings |
| 22 reference payslips, option present and off | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, identical |
| Nine upgrade paths (1.44.0 to 1.48.0 databases) | 0 differences in loans, payslips and leave; integrity ok; a backup each time; schema stays 51 (`upgrade-paths.json`) |
| Money balance, money still owed | 225 000 = 183 004 + 41 996, difference 0,00, identical to before (`money-balance.txt`) |
| Same month, 1.54.0 and 1.55.0 | 18 payslips each, 0 differences (gross 1 066 000,00, net 820 215,71) (`same-month-1.55.0.txt`) |
| Version inside the installer (extracted into a fresh folder) | 1.55.0+ this commit |

Re-run on the final installer itself (extracted into a fresh folder, 1.55.0+b2e64aa): nine upgrade paths 0 differences,
the same month 18 payslips identical (gross 1 066 000,00, net 820 215,71), money balance identical.

**Installer:** `installer\output\OptiPaie PRO Setup.exe`, about 152 MB (159,2 million bytes).

## 7. Published and served (2026-12-07)

- Release `v1.55.0` built by GitHub from commit `8def669` (the program is the same code as the tested `b2e64aa`; only
  documents and two tests changed). The first run stopped on two tests: run at 00:54 in Algiers, they expected the build
  server's UTC day. The program was right. The tests now compare Algiers days.
- **Downloaded anonymously, as a customer does**, and compared with what GitHub publishes: all three files match.

| File | Size | SHA-256 |
|---|---|---|
| OptiPaie-PRO-Setup.exe | 159 233 642 | `574fb07303f92e0c69ecef77f84730f0192d8bec1f724b9b202b5803269523b0` |
| OptiPaie-PRO-Update.exe | 37 944 251 | `5e64b0e73b28186fd69ad8f68dd4c139f65c7b200930d529c2d14c6648a76db2` |
| OptiPaie.PRO.msi | 23 547 904 | `e19b79194229c2440ea3b01a126c58e8399f898b8cc1ee4059adaaee15e3f34b` |

- **On that downloaded file** (unpacked into a fresh folder, version 1.55.0+8def669): the nine upgrade paths, 0
  differences, schema 51, a backup each time; the same month, 18 payslips identical (gross 1 066 000,00, net
  820 215,71); the money balance identical (difference 0,00).
- **Served:** `version.json` says 1.55.0 (GitHub and the public CDN); the update link answers 200.

## 8. The key button, end to end (2026-12-07)

1. A test licence was created on the real server.
2. The new desktop admin opened it. You signed in yourself.
3. In the card, 2 users and 12 months were set, then « Générer la clé » was pressed through Windows accessibility. The
   key appeared in the card. The server holds it as `online`, 2 users, 12 months, unused.
4. That key was entered the way the program sends it, and the program's own office PC opened against the real server:
   - **2 places**, until 07/12/2027 23:59:59 in Algiers;
   - two online users switched on;
   - a third refused (`too_many_users`);
   - the users screen reads « Utilisateurs en ligne : 2 sur 2 · jusqu'au 07/12/2027 »
     ([key-button-users-fr.png](img/key-button-users-fr.png), [ar](img/key-button-users-ar.png); join code masked).
   Proof: `tests/OptiPaie.UiTests/KeyButtonProof.cs` ([Explicit]).
5. The licence was opened again in the admin: the card reads « 2 utilisateur(s) en ligne · jusqu'au 07/12/2027 ».
6. Everything the test created was deleted: the licence, key, module, devices and journal lines, and the online copy.
   Your licences are identical before and after: 821 licences, 96 active, 95 devices, the same fingerprint of every
   licence and module.

One thing to know: the test window could not open « Licences » from the sidebar through accessibility (a WPF
sidebar button answers only a real click). It used the sidebar's own command instead. Everything else was the admin's
own window and buttons. My first try also erased the saved sign-in file on this PC; you signed in again, and the file
is back.
