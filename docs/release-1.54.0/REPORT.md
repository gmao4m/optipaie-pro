# OptiPaie PRO 1.54.0: the online user (staged, not published)

Optional, paid, off by default. The administrator's PC stays the only place where data is decided.

## What you must know before selling it

1. **An online user can save only while the administrator's PC is on and connected.** Otherwise he reads and prints.
2. **The server part has never run on Supabase.** It ran on this PC with a test database. See `DEPLOY.md` before publishing.
3. **There is no « attendance only » role today.** The roles are Administrateur, RH, Paie, Comptable, Lecture seule. No
   rule was added, as you asked.
4. **If the administrator leaves his program open on a section, nobody else can save in it.**
5. **If a connection is cut, the section is freed within 50 seconds.** If the person leaves or closes, at once.
6. **Attached files** (candidate CVs) do not travel.
7. **About 210 000 server calls a month per online user** (8 h a day). Check your Supabase plan before setting the price.

## The proof

Three separate copies of the program on **one** PC, each with its own data folder, and a test server on the same PC. It
was not done on two physical computers.

| Step | What happened |
|---|---|
| Switch on | Asks for the subscription key once, makes a backup, shows one code |
| Join | New copy, « Rejoindre une entreprise », code. The administrator's screen asked. After « yes » the data arrived |
| Same data | 9 tables compared row by row on the three copies: identical |
| Attendance | The RH user marks an absence; the administrator's open screen shows it 1 to 2 seconds later |
| Save lock | The second person sees your sentence with the name, and nothing is written. Both directions |
| Lock released | He leaves: the other saves at once. A filled form that was refused stays filled |
| Month run | Run from the payroll user's PC: 8 payslips. The RH user read « Calcul de la paie en cours : quelques secondes » for 3.5 s |
| No connection | Every section opens, for RH and for Paie. Saving is refused in one sentence. The time of the data stays in the header |
| Subscription ended | The administrator still saves. The online user reads. One « renew » button appears |
| Reset / revoke | The old PC closes and its copy is erased. The same code then opened the new PC |
| Last user switched off | Server: 0 rows left. Administrator: all data still there |
| Encryption | Names, company and amounts searched in everything the server received: not found |

Found by this proof and fixed: the joining PC called the server without pause while waiting; the attendance screen jumped
back to today; offline, the « Évaluation » section could not be opened; a screen stayed on old data after a cut.

## Checks on the final installer

| Check | Result |
|---|---|
| Test suite | **2 084 passed, 0 failed** (2 069 + 15 new). UI: 29 passed, 1 skipped (the same) |
| Clean build | 0 errors, the same 5 warnings |
| 22 reference payslips, option present and off | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, identical |
| Nine upgrade paths | 0 differences in loans, payslips and leave. Schema stays 51 |
| Money balance, money still owed | 225 000 = 183 004 + 41 996, difference 0,00 |
| Same month, 1.53.0 and 1.54.0 | 18 payslips each, 0 differences |
| Option off | No file written, no call to the server (tested) |

**Installer:** `installer\output\OptiPaie PRO Setup.exe`, 159 215 398 bytes (151,8 MB).
