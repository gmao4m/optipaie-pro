# Online users — the journey, proved on the published 1.61.1 (2026-12-10)

Build: `OptiPaie.PRO.msi` downloaded anonymously from the v1.61.1 release,
sha256 `45567d89…d742` = the checksum GitHub publishes. Setup.exe `888c4a8b…cde`, Update.exe `ec44d5b8…7e4`, same.
Real server (bajiomgtkpdqyvgpigsc). Test licence only (« TEST CLAUDE 1.61.0 (a supprimer) »), deleted at the end.

Four program copies on this one PC, each with its own data folder, driven only through accessibility actions:

| Copy | Plays | Who |
|---|---|---|
| o61 | the office (owner) | Administrateur |
| p61 | 2nd PC | karim, Ressources humaines |
| q61 | 3rd PC | nadia, Gestionnaire de paie |
| r61 | karim's « new PC » after « Réinitialiser le PC » | karim |

**What one PC cannot prove:** two real networks, a real cable pulled out, a PC asleep, two Windows accounts.
The four copies share one internet line and one Windows user. The cut connection was simulated by pointing one
copy at a dead address; the « cable pulled » timing comes from the automated test (stand-in server).

## A1–A2 registration and his own password

| Step | Seen on screen | Time |
|---|---|---|
| Office: « Utilisateurs », name, full name, initial password, role, « Ajouter » | « Utilisateur créé. À sa première connexion, il choisira son propre mot de passe. » | ≈ 1 min |
| Office: tick « Utilisateur en ligne » | the code window opens at once, code on its own line, « Copier » below | 1 click |
| New PC: « Rejoindre une entreprise », paste code, OK | « En attente de l'accord de l'administrateur… » | 3 clicks |
| Office receives the question | « Karim Benali veut rejoindre depuis un nouveau PC (SURFACE). Autoriser ? » | 15.4 s (nadia: 16.8 s) |
| Office: « Autoriser » → the new PC opens | asks him to choose his password | 12.2 s (nadia: 25.9 s) |
| First opening: password too short | « Le mot de passe doit contenir au moins 10 caractères. » | |
| First opening: chooses his own | « Choisissez votre mot de passe … Il reste sur ce PC : l'administrateur ne le verra jamais. » → opens | |
| Next opening | « Mot de passe de Karim Benali » + « Mot de passe oublié ? Demandez à l'administrateur … » | |
| Wrong password ×3 | « Mot de passe incorrect. » (box emptied, a wait that grows) | |
| His menu « Changer mon mot de passe »: wrong current | « Le mot de passe actuel est incorrect. » | |
| Same, right current + new twice | « Votre mot de passe a été changé. » | |
| Office « Réinitialiser le mot de passe » | « Mot de passe réinitialisé. À sa prochaine connexion, il choisira le sien. » | |
| His next opening | « L'administrateur a réinitialisé votre mot de passe. Choisissez-en un nouveau … lui ne le connaîtra pas. » (old one not asked) | |
| The opening after that | asks his (new) password again, not a new choice | |

His password was searched as plain text: not in his member.dat (decrypted), not in his data copy, not anywhere in the
office's data folder. His copy holds every user's password field EMPTY and only a reset mark (« R… »).

Clicks for the owner to add one person: ≈ 8 (Utilisateurs, 4 fields, role, Ajouter, switch on) + Copier + Autoriser.
Owner steps: create the user, switch him online, send the code, allow his PC. The person: install, 3 clicks, choose a password.
Installing Setup.exe itself was not timed here (the copies were made from the downloaded MSI).

## A5 salary on each role's PC

See `03-roles-salary-on-each-pc.md`: Administrateur, RH, Paie, Comptable hold salary amounts (YES); Lecture seule: NO.
Confirmed on the sandbox copies: karim (RH) and nadia (Paie) both hold 31 base salaries.

## A6 what crosses (both ways)

| What | From | Seen at the other end | Time |
|---|---|---|---|
| Attendance (absent) | karim → office | yes | ≈ 6 s |
| Per-employee working week (AIT AHMED works Saturdays) | karim → office | yes | ≈ 13 s |
| Advance 20 000 / 10 000 a month | nadia → office | yes, movement « Granted 20000 » | 4 s |
| « Calculer sa paie » on nadia's PC | — | « Retenue sur avance échéance 1 sur 2 » 10 000, net 22 665,73 DA | |
| Payslip saved on nadia's PC | nadia → office | « Remboursement de prêt enregistré : 10 000,00 DA. »; saving again refused | |
| Payslip deleted on nadia's PC | nadia → office | the 10 000 is given back (Reversed) | 3 s |
| Device import (a stand-in MB360 device: 3 people, 18 punches; « Voir ce jour », « Aperçu », « Enregistrer ») | karim's new PC → office | « 9 jours écrits, 18 pointages gardés dans notre historique. » Office: 1 device, 3 links, 18 punches, 9 days, 0 duplicate days; karim's copy identical | 4 s |
| Same import a second time | | « 0 jours à écrire », « Enregistrer » greyed | |
| Month run (« Traiter tout le mois ») while karim has « Paie » open | office | refused: « Karim Benali utilise cette section en ce moment… »; nothing saved | |
| Same run once karim's screen had been untouched 5 min | office | « 20 réussi(s) · 11 ignoré(s) · 0 échoué(s) »; 22 December payslips on both PCs, 0 duplicates; the 20 000 DA of instalments taken once | |
| Arabic name typed at the office | office → karim | yes | |

## A7 the lock

- Office refused while karim is in the section: « Karim Benali utilise cette section en ce moment. Vous pouvez consulter et imprimer. L'enregistrement est bloqué jusqu'à son départ de la section. »
- Karim refused while the office is in it: « Administrateur utilise cette section en ce moment… » (the office is named « Administrateur »).
- **A refused form stays filled:** the « Modifier l'employé » window stayed open with « آيت أحمد / كمال » typed; after karim left, the same form saved on the first try, 9 s later.
- Section freed after a cut connection: 9.4 s (automated test, stand-in server).
- **Payroll screen left open all day:** karim's « Paie » screen was left untouched. 3 minutes after his last action the office was still refused; after 5 minutes without a key, click or wheel his screen stopped holding the section and the office's month run went through. Moving the mouse alone does not count as activity. As soon as he types or clicks again, he holds it again.
- Note: a device import into a month that already has payslips is refused day by day: « … jours de mois clôturé » (« Certains jours sont dans un mois clôturé : ils ne sont jamais modifiés. »). That is why the import test used October.

## A8 failures

| Case | Exact sentence | Result |
|---|---|---|
| No internet on the 2nd PC | header « Données du 10/12/2026 20:10 »; on save: « Pas de connexion avec le PC de l'administrateur. Vous pouvez consulter et imprimer. Rien n'a été enregistré. » | nothing saved, back to « Données du 20:15 » when the line returns |
| Office program CLOSED, nadia enters 3 attendance days + an advance | « Votre saisie est enregistrée : elle arrivera au bureau dès que l'administrateur ouvrira le programme. » | all arrived once; office closed/reopened twice more: 3 copies identical, no duplicate, money balanced |
| Connection dropped mid-save | automated test « When_the_office_vanishes_without_a_word_what_he_adds_waits_for_it » | the entry waits, arrives once |
| Subscription suspended / ended | office: « Abonnement en ligne terminé : renouvelez-le dans « Utilisateurs ». » · online user: « L'abonnement en ligne de l'entreprise est terminé : vous pouvez consulter et imprimer. Demandez à l'administrateur de le renouveler. » | office calculated, printed (PDF), SAVED a payslip with a 10 000 instalment; after the resume it reached both PCs once |
| Remove access | question « Retirer l'accès en ligne de « nadia » ? Sa copie des données sera supprimée. Vos données restent ici. » · her PC: « L'administrateur a fermé l'accès de ce PC. Les données de l'entreprise ont été supprimées d'ici. » | copy erased in 4.1 s, seats 3 → 2 used |
| Reset device | « « karim » change de PC ? L'ancien PC perd les données, le même code ouvrira le nouveau. » | old copy erased in 6.1 s; the SAME code joined a new PC (31 employees, 23 payslips, 5 loans); seats unchanged |
| Seats full | « Toutes les places en ligne de votre abonnement sont prises. Pour ajouter quelqu'un, demandez une clé avec plus de places, ou retirez l'accès d'un autre utilisateur. » | nothing switched on |

Known limits seen:
- While nadia's program was running when the subscription was suspended, she read « Le PC de l'administrateur est fermé… » instead of « abonnement terminé » (the office's one-time notice did not reach her). After restarting her program she read the right sentence. Karim read the right sentence at once. Online stopped for both either way. An attempt to fix this made the office refuse its own saves in a test, so it was withdrawn; not fixed.
- After the owner resumes a suspended subscription, the office noticed by itself after 4 min 11 s (regular check); a restart notices at once.
- Seats can only go up: « Le nouveau nombre de places doit être plus grand que l'actuel (3). »

## Money, three copies

After every round (advance, deduction, deletion, re-run, office closed ×3, suspended save):
granted 385 000 = deducted 295 000 + remaining 90 000 (after the December month run) → difference 0, on the office, karim and nadia alike; no payslip deducted twice.

## B — admin side, on the test licence only

Every action is in the admin log with time and who: module_key.generate (1 seat), module.activate, online.seats 1 → 3
(same expiry 10/12/2027, karim kept), module_key.generate (renewal), module.activate (expiry → 20/12/2027, seats 3 kept),
online.suspend, online.resume.
Usage this month (real server): 133 counted calls, 1.4 MB received, 0.9 MB online storage, database 18.7 MB in total.

## B6 — attacks on the subscription (test licence only, nothing else touched)

| Attack on the server | Office reopened | What it did next |
|---|---|---|
| Online subscription set to expired yesterday | opened in 5.7 s, line « Abonnement en ligne terminé : renouvelez-le dans « Utilisateurs ». », 22 December payslips still there | calculated BENALI October, saved (« La paie a été enregistrée dans l'archive. »), exported the PDF (1 page, « BENALI Karim », « Octobre 2026 ») |
| Online subscription row DELETED | opened in 6.2 s, same line, same data | calculated and saved BOUDIAF October |
| Karim's PC during both | « L'abonnement en ligne de l'entreprise est terminé : vous pouvez consulter et imprimer. Demandez à l'administrateur de le renouveler. » | could read and print, not save |

Only the online part stopped. The offline program opened, calculated, printed and saved every time.
Found while restoring: the seat count is stored on the subscription row itself, so deleting the row and adding it back
gave « 2 من 0 » (2 used of 0 places) until the seats were set again. The two people already online were not cut off.

## Arabic walk (for the customer guide), 2026-12-10 21:25–21:40

New person « yasmine » (مسيّر الأجور) added and joined from a fresh PC, all in Arabic:
« تمّ إنشاء المستخدم. عند أوّل دخول سيختار كلمة مروره الخاصة. » → code window → « Yasmine Ferhat يريد الانضمام من جهاز جديد (SURFACE). هل تسمح؟ »
→ « أسمح » → her PC reopened in 14.9 s and asked her to choose her password → in, as « Yasmine Ferhat · مسيّر الأجور ».
Lock sentence in Arabic: « Administrateur يستعمل هذا القسم الآن. يمكنك الاطّلاع والطباعة. الحفظ مقفل إلى حين خروجه من القسم. »
Change PC question: « هل غيّر « yasmine » جهازه؟ الجهاز القديم يفقد البيانات، ونفس الرمز يفتح الجهاز الجديد. » (answered « لا »).

Small faults seen in Arabic (display only, nothing lost):
- The first screen of a new PC is in French; only the join button is in both languages.
- After joining, the new PC opens in French even if Arabic was chosen before: the choice is not carried into the company copy.
- The month list on the payroll screen stays in French (Janvier … Décembre).
- The office is named « Administrateur » in the Arabic lock sentence.
- In the join box, the code is shown with its five groups in reverse order (right-to-left display); the code itself is read correctly and joined.
