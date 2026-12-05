# OptiPaie PRO 1.54.0: the online user (staged, not published)

Optional, paid, off by default. The administrator's PC stays the only place where data is decided.

1. **Calls per online user per month: about 1 500, against 210 000 before** (measured on the real server, 8 hours a day,
   22 days). A save between two PCs makes no call at all.
2. **Real server and two real machines: yes.** The server part is deployed on your Supabase project. The whole proof ran
   there, and again across your PC and a Windows machine in a Microsoft data centre (another country, another network).
3. **Ready to publish: yes.** Every check below is green. Nothing is missing on the program's side; before selling,
   set the price knowing that messages, not calls, grow with use (part 1).

## 1. The server is no longer asked every four seconds

Each PC keeps one connection open to Supabase (its Realtime service). The other PC is told the moment something
changes; when nothing changes, nothing travels. The mailbox is checked once every 15 minutes as a safety net (after a
server hiccup: 5 s, 10 s, 20 s… up to 3 minutes).

Measured on the real server, the office and one online PC connected and nobody typing for 16 minutes:

| | Before | Now |
|---|---|---|
| Server calls, 16 quiet minutes | about 320 | **2** |
| Server calls per online user per 8-hour day | about 9 600 | **60** (+ the morning copy, a few calls) |
| Server calls per online user per month (22 days) | about 210 000 | **about 1 500** |
| A save from one PC to the other | 2 to 4 calls | **0 calls**, about 18 small messages on the open connection |

What it costs you on Supabase (both kinds of use are counted; the plan of your organisation is not visible to me):

| Per month | One online user | Included in Free | Included in Pro |
|---|---|---|---|
| Function calls | about 1 500 | 500 000 (about 330 online users) | 2 000 000 (about 1 300) |
| Realtime messages | about 2 600 quiet + about 20 per save (100 saves a day: about 46 000) | 2 000 000 | 5 000 000, then 2,50 $ per million |
| Open connections | 1 per PC (office + online PCs) | 200 at the same time | 500 at the same time |

An example: 30 customers with 1 online user each, 100 saves a day each: 45 000 calls and 1,4 million messages a month,
inside the Free plan. The extreme: all 93 customers with 3 online users each: 420 000 calls (still inside Free) but about
13 million messages, so about 20 $ a month above the Pro plan. Messages, not calls, are now what grows with use.

## 2. On the real server, and on two real computers

**Deployed on project bajiomgtkpdqyvgpigsc, 2026-12-05:** `validate`, `activate`, `activate-module` (version 5),
`online` (new) and the database part `0008_online.sql` (one « online » module, four tables). Version 5 is exactly the
live version 4 plus two changes: programs before 1.54.0 never see the « online » module, and a subscription can be
renewed after its end date. Checked after the deployment: a licence validates as before (same answer, 0,8 s), and the
licences you sold are untouched (93 active, 92 devices, before and after). The test licence I used was deleted at the
end, with every line it left.

**The whole proof on the real server** (one PC, 12 steps, one run): switch on, join, same data, attendance, the save
lock both ways, the month run, no connection, subscription ended, reset, revoke, switch off, the office closed, the
office vanishing, encryption. **12 passed out of 12.** A save takes 0,17 s; the other PC sees it 0,4 s later.

**The same on two computers** (`two-machines-office.txt`, `two-machines-person.txt`): the office on your PC and your
connection; the second person (role Paie) on a Windows machine of Microsoft in the United States. They share nothing but
your Supabase.

| Step | What happened |
|---|---|
| Join | The code typed on the other machine; your PC was asked; 9,7 s later it had the data: the same 3 employees, the same pay |
| Attendance | Saved from the other machine through your PC in 0,8 s |
| Save lock | He holds attendance: your PC is refused. Your PC holds it: he is refused, with « Direction » |
| Month run | He was told in 0,2 s; attendance was held for him; released at the end |
| Office closed | See part 3: everything arrived the next morning, once |
| No connection | His machine lost its connection: your PC saved in his section 5 seconds later; when he came back he had your entry |
| Subscription ended | Your PC kept working and saving; he read only; when it was renewed he was back |
| Reset, revoke | His old copy was closed and erased; the same code opened a new PC; revoked: closed |
| Switch off | 0 rows left on the server |
| Encryption | The company name, the employees' names and the amounts were searched in every byte both machines sent and in every row the server kept, including the entries waiting overnight: not found |

**What was different on the real server**

| | Test server on this PC | Real server |
|---|---|---|
| Speed | a save 0,05 s | a save 0,17 to 0,34 s; the other PC sees it 0,4 to 0,9 s later. First call after a pause 1,7 to 2,6 s (the server wakes up), then 0,8 s |
| A PC that disappears without a word (sleep, cable, Wi-Fi) | said at once | said after about **63 s**, and sometimes **never** (the server also limits each connection to 5 « I am here » notices per 30 s) |
| A brief server error at start | never happened | happened once: the PC then waited 3 minutes before trying again |
| Permission rules | not applicable | the four tables refuse everything to the program's public key: reading returned nothing while rows were there, writing was refused |
| Limits | none | none reached (200 connections Free, 500 Pro) |

Both differences were fixed and proved there: a PC that disappears is now asked « still there? » at the moment it would
block somebody (no answer in 4 seconds: its section is free), and a server error is retried after 5 seconds.

## 3. The second person works when the administrator is not there

- With the administrator's program closed, an online user may **add** attendance days, leave requests and advances.
  The entry waits on the server, encrypted, and is entered on the administrator's PC when it opens, through the same
  rules as his own screens. He sees one sentence: « Votre saisie est enregistrée : elle arrivera au bureau dès que
  l'administrateur ouvrira le programme. »
- **Changing an existing record still needs the administrator connected** (« Ce jour a déjà été saisi au bureau » if the
  office entered the same day meanwhile).
- **Five minutes without a key or a click frees the section** for the others; it is his again when he comes back.
- **The office's PC that goes to sleep** is noticed in less than a second at his next save; his entry then waits for it.

**Proof, two machines:** your PC's program closed; on the other machine 3 attendance days and an advance of 5 000 DA.
Your PC opened: 5 attendance days (yours and his), **0 duplicates**, advances **6 000 DA** (his 1 000 and 5 000), the
advance ledger **6 000 DA**, one line of history written in his name. Closed and opened twice more: the same figures.

## 4. What each role has on its own PC

Built from a copy of a real database where every pay amount was replaced by a unique number, then the very copy an
online user receives was searched cell by cell and byte by byte (test `OnlineRoleProof`, run on a copy, never on your
live data).

| Role | Sections it opens | Salary amounts physically on its PC | Advance and loan amounts on its PC |
|---|---|---|---|
| Administrateur | all 19 | **YES** | YES |
| RH | dashboard, employees, payroll, attestations, contracts, attendance, leave, loans, loans report, recruitment, performance, training, assets, work certificate, archive, reports | **YES** | YES |
| Paie | dashboard, employees, payroll, CNAS, attestations, contracts, attendance, leave, loans, loans report, work certificate, archive, reports | **YES** | YES |
| Comptable | dashboard, employees, payroll, CNAS, attestations, contracts, attendance, leave, loans, loans report, training, assets, work certificate, archive, reports | **YES** | YES |
| Lecture seule | dashboard, employees, attestations, contracts, attendance, leave, loans, loans report, recruitment, performance, training, assets, work certificate, archive, reports | **NO**: 0 of 168 amounts in the file, 0 free pages, and none after a salary change | YES (he opens the loans screen) |

What you can say: **« Un utilisateur en lecture seule n'a aucun salaire sur son PC. »** You cannot say it of RH, Paie
or Comptable: their role lets them see salaries, so the salaries are on their PC. One limit: a user moved down from a
salary role to read-only should be revoked and joined again, so that his PC starts from a clean copy.

## Not done, and why

- **The GitHub repository used for the second machine** (private, `optipaie-online-proof`) is emptied: no program, no
  run, no log left. It could not be deleted: the saved GitHub key may create repositories but not delete them. It
  holds one line of text.
- **No cable was pulled by hand.** The real server's behaviour was measured with a connection that is frozen (the bytes
  stop, nothing is closed) and with a closed connection: 63 s and 1 s.
- **Attached files** (candidate CVs) still do not travel.
- **To sell the option** you generate the customer's key as for any module, in the admin console (`admin/index.html`,
  « Utilisateurs en ligne », with the end date of the subscription). The installed « OptiPaie PRO Admin » has no module
  screen.

## Checks on the final installer

| Check | Result |
|---|---|
| Test suite | **2 088 passed, 0 failed** (2 084 before + 4 new). Interface: 29 passed, 1 skipped (the same) |
| The proof on the real server | 12 passed out of 12, in one run; two machines: both passed |
| Clean build | 0 errors, the same 5 warnings |
| 22 reference payslips, option present and off | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, identical |
| Nine upgrade paths (1.44.0 to 1.48.0 databases) | 0 differences in loans, payslips and leave; integrity ok; schema stays 51 |
| Money balance, money still owed | 225 000 = 183 004 + 41 996, difference 0,00 (identical to before) |
| Same month, 1.53.0 and 1.54.0 | 18 payslips each, 0 differences (gross 1 066 000,00, net 820 215,71) |
| Option off | No file written, no call to the server (tested) |

**Installer:** `installer\output\OptiPaie PRO Setup.exe`, about 152 MB (159,2 million bytes). **Not published.**
