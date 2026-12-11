# OptiPaie PRO 1.62.0 — the first screen put back, then made clearer (NOT published)

Base: 1.61.2 (`16b0413`). Nothing of this is published. The 1.61.2 announcement (`version.json`) is still held at 1.61.1.

## 1. What the first attempt removed (never published), and where each one is now

The first 1.62 attempt was built in this worktree only; no customer ever received it. Compared with 1.61.2 it had removed:

| Screen | Removed in the first attempt | Now |
|---|---|---|
| First screen | « Votre adresse e-mail » field | back, same place, same behaviour |
| First screen | « Mot de passe » field | back, same place, same behaviour |
| First screen | « OU » separator before the free trial | back |
| First screen | « Essai terminé » message | back |
| First screen | « Utiliser ma clé (reçue à l'achat) » link (from the sign-in mode back to the key form) and that sign-in mode itself | back |
| First screen | window title « OptiPaie PRO — Bienvenue » | back |
| First screen | the « Rejoindre une entreprise » button at the top | kept, MOVED under the main button as the link « J'ai un code de mon responsable » |
| Sign-in screen | « Entrer avec ma clé (reçue à l'achat) » button | back |
| Sign-in screen | « Mot de passe oublié ? » for a user (the 1.61 message) | back as it was |
| Opening | the « create the owner account » window (installs with data but no account) | back exactly as in 1.61.2 |

Proof that nothing is missing now: every text, field, button, command and named element of the first screen, the sign-in
screen, the online sign-in window, the code window and the users window was listed in 1.61.2 and in 1.62.0 and compared.
Nothing of 1.61.2 is missing. One label is renamed: the key label « Clé de licence » → « Votre clé (reçue à l'achat) ».
Everything else is an addition.

Renamed (words only): main button « Créer mon compte et activer » → « Commencer »; « Adresse email » → « Votre adresse e-mail »;
« Nom de la société » → « Nom de votre entreprise »; « Rejoindre une entreprise » → « J'ai un code de mon
responsable »; the error sentences in plainer words (FR and AR).

## 2. The online user signs in with what the administrator gave him

1. The administrator creates the user (username, full name, initial password, role), as always.
2. He ticks « Utilisateur en ligne ». The code window now shows the **username beside the code**, and the steps say:
   give him three things, the code, the username and the password.
3. The second PC: « J'ai un code de mon responsable » → the code → the office answers « Autoriser ».
4. The second PC asks for **the username and the password he was given**. A wrong one: « Nom d'utilisateur ou mot de
   passe incorrect. Tapez ceux que votre responsable vous a donnés. »
5. Right after: he chooses his own password. Every later opening asks his own.
6. After « Réinitialiser le mot de passe » at the office (with a new password): his PC asks for the new given one (his old
   own one is refused), then he chooses a new own one.

How the given password is checked without sending it: the office puts the salted check of that user's password (never
the password) inside the copy sealed for that user only. His PC takes it out of the data at once, keeps it encrypted in
its own file, uses it once, and forgets it when he has chosen his own. An office still on 1.61 sends no check; his PC
then does as in 1.61 (he chooses his own).

Proved on screen (real server, test licence only): office copy `off62` (Arabic) and a brand-new second PC `mem62`
(French, then Arabic for the reset). Screens `C01`–`C10` and `D01`–`D05`. Office question 4.6 s after the code was sent.
Automated: `OnlineLinkTests.He_first_signs_in_with_the_username_and_password_he_was_given_then_chooses_his_own`
(join, wrong username, wrong password, right ones, choose own, reset with a new one, old one refused, nothing in clear on
his PC) and `An_office_on_an_older_version_sends_no_check_and_his_PC_does_as_before`.

## 3. The four screens, driven in French and Arabic

| Screen | Works | Was broken | Changed, and why |
|---|---|---|---|
| First screen | all fields, « Commencer », errors per field, trial, vendor code, the two links, language buttons | the link « J'ai un code de mon responsable » held an accessibility click until its window closed (a screen reader would hang) | the code window now opens a moment after the click |
| Registration (same screen) | e-mail + password + company + key → recovery code → company → program, FR and AR | error sentences used « licence/activation » jargon | plainer words (« Vérification de votre clé… », « La clé n'est pas complète… ») |
| Reinstall (link on the same screen) | same e-mail, password, key + backup file → the program reopens on the old PC's data (company, 3 employees, 2 users) → sign-in → program | — | — |
| Sign-in screen | e-mail or username, one-sentence error, box emptied, « Entrer avec ma clé », forgot password, updates | the two language buttons were drawn UNDER the card (cut off), and the bottom button could be cut | buttons in their own row above the card, window sized to its content; a test now fails if it comes back |
| Join (code window + online sign-in) | code, waiting, allow, given username/password, own password, reset | after a reset the window said « Première ouverture sur ce PC » | sentence no longer says « first opening » |

Nothing else was changed on these screens.

Found by the « opens as before after an update » check, and fixed:
- **Change-password request dropped by the update.** 1.62.0 clears, once, the « must change password » marks that versions
  before 1.61.0 wrote but never showed (they stopped users at opening after 1.61). As first written it also cleared marks
  made by a real reset in 1.61.0–1.61.2, so the user's change request was lost. Now only marks dated before 1.61.0's
  publication (2026-12-10 17:18 UTC) are cleared; a reset made with 1.61.x is still asked. Test:
  `Old_must_change_password_marks_are_forgotten_once_and_new_ones_are_kept`.

Seen, NOT caused by 1.62.0 (the published 1.61.2 does exactly the same on the same data), not changed:
- Data from 1.39.0/1.40.1 where the owner was signed in: the update first shows the one-time « Votre code de récupération »
  window (the account gets its recovery code), then the program.
- Data from 1.39.0/1.40.1 with no owner account at all: the update asks to create the owner account (the window put back
  under rule zero). 1.39/1.40 opened the program directly. Changing this means removing or skipping a screen: owner's decision.

## 4. Simpler = layout and words

- One main path (the form and « Commencer »), with two small links under it: « J'ai un code de mon responsable » and
  « Je réinstalle sur un autre ordinateur ». The trial and the vendor code stay where they were.
- Language chosen on the screen itself (« Français » / « العربية »), on the first screen and on the sign-in screen.
- Rules kept: data on disk → the first screen is never shown; the key is typed once; an update changes nothing about
  opening (the nine upgrade paths below).

## 5. Screens a new customer sees, in order (`docs/release-1.62.0/screens/`)

The key, the recovery codes and the join codes are hidden with a dark box (the repository is public).

- New customer, FR and AR: `A01-premier-ecran` → `A02-rien-tape` → `A03-lien-reinstaller` → `A04-rempli` →
  `A05-code-de-recuperation` → `A06-choisir-entreprise` → `A07-nouvelle-entreprise` → `A08-programme` (`-fr` / `-ar`).
- Reinstall on a new PC: `B01-reinstaller-sauvegarde-choisie-fr` → `B02-connexion` → `B03-connexion-mauvais-mot-de-passe` →
  `B04-programme-restaure` (`-fr` / `-ar`).
- Online user: `C01`…`C10` (office in Arabic, second PC in French; the code window `C03` in both), then the reset `D01`…`D05`
  (Arabic).

## 6. Final checks on the installer

See `docs/release-1.62.0/FINAL-CHECKS.md`.

## Open question for the owner

None blocking. Unused text entries from the first attempt (`First_Name`, `First_Start`, …) are left in the language files;
they show nowhere.
