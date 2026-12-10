# OptiPaie PRO 1.60.0 — nobody could create a user

## 1. The cause

**What was typed in « Mot de passe initial » never reached the program.**

- The field was connected to the screen's code through a small helper, `PasswordBoxAssistant`. That helper only began listening to the keyboard after its value had changed once.
- The screen's value started empty (`UsersViewModel._newPassword = string.Empty`), exactly like the helper's own starting value. So nothing ever changed, the helper never began listening, and the screen always handed an **empty** password to the check.
- File and lines in 1.59.0: `src/OptiPaie.Desktop/Behaviors/PasswordBoxAssistant.cs:16` and `:24-34`, used at `src/OptiPaie.Desktop/Views/UsersWindow.xaml:79`. The empty value was read at `src/OptiPaie.Desktop/ViewModels/UsersViewModel.cs:221` (« Ajouter ») and `:257` (« Réinitialiser le mot de passe »).
- The sentence said « 4 caractères » although the rule is 10 (`UserService.MinPasswordLength = 10`). The translated text for `User_PasswordTooShort` in `Strings.resx` / `Strings.ar.resx:1131` was never updated when the rule changed from 4 to 10.

Reproduced on the **published** 1.59.0 (downloaded, checksum equal to GitHub's):
- typed `Bureau2026` (10 characters, the field shows 10 dots) → « Le mot de passe doit contenir au moins 4 caractères. »
- Screens: `screens/01-users-159.png`, `02-typed-159.png`, `03-refused-159-box.png`.

**The fix:**
- The field is read directly at the moment the button is pressed (`NewPasswordBox.Password`, handed to the screen's code by the window), and emptied after a successful save.
- The helper is deleted; nothing else used it.
- The sentence now says 10, in French and in Arabic.

## 2. Every place a password is typed

| Where | How the value is read | In 1.59.0 |
|---|---|---|
| Users screen — « Ajouter » | the broken helper | **BROKEN** → fixed |
| Users screen — « Réinitialiser le mot de passe » (same field) | the broken helper | **BROKEN** → fixed |
| Sign-in (`LoginWindow`) | read from the field at the click | works |
| Owner first setup (`OwnerSetupWindow`, password + confirmation) | read from the field at the click | works |
| Recovery (`RecoveryWindow`, password + confirmation) | read from the field at the click | works |
| Licence account sign-in (`ActivationWindow`) | read from the field at the click | works |
| Admin app sign-in (`OptiPaie.Admin LoginWindow`) | read from the field at the click | works |
| Admin app « codes hors ligne » secret phrase ×2 | read from the field at the click | works |
| Changing one's own password | **does not exist anywhere** | — (listed below) |

**Result: 1 broken field, used by 2 buttons. Both fixed.**

The test `UsersPasswordFieldTests` types into the real field of the real window and presses the real buttons:
- an accented + Arabic + spaces password creates the user;
- he signs in with exactly that password;
- a reset with a new password works, and the old one no longer works;
- the sentence says the real minimum in both languages.

## 3. Proved on screen (sandbox copy of 1.60.0, accessibility actions by window handle, sandbox process checked each time)

Nothing was written in the database by hand. Values were typed into the field with the field's own accessibility value action.

| Step | Result | Screen |
|---|---|---|
| Create « gerant », Administrateur, `Bureau2026` (10) | created, « Utilisateur créé. » | 10, 11 |
| Red warning « Créez au moins un administrateur actif… » | gone; the box « Exiger une connexion au démarrage » can be ticked | 11 |
| 3 characters `abc` | refused: « Le mot de passe doit contenir au moins 10 caractères. » | 12 |
| Empty field | refused, same sentence | 13 |
| « amina », Gestionnaire de paie, `Été 2026 كلمة سر` (spaces, accent, Arabic) | created | 14, 15 |
| Sign in « amina » with `Ete 2026 …` (no accent) | « Mot de passe incorrect. » | 17 |
| Sign in « amina » with `Été 2026 كلمة سر` | signed in, « Amina Paie · Gestionnaire de paie » | 18 |
| « gerant » resets amina to `Nouveau-2026-x` | « Mot de passe réinitialisé. » | 20 |
| amina with the old password / the new one | refused / signed in | 21 |
| In Arabic: 3 characters | « يجب أن تحتوي كلمة المرور على 10 أحرف على الأقل. » | 31 |
| In Arabic: create rh1 (الموارد البشرية), deactivate, delete | « تمّ إنشاء المستخدم. », « حذف هذا المستخدم؟ » | 32 |

## 4. The road to the online option, from the screens only

On the same sandbox copy, signed in as the administrator « gerant » (created through the screen):

- Ticking « Utilisateur en ligne » on amina's row: the joining code appears after **3,3 s** (the very first time on a copy, the switch took about 24 s: copy of the data + the server).
- The seat line reads « Utilisateurs en ligne : 1 sur 1 · jusqu'au 08/12/2027 ».
- Screens 26, 27 (code masked: the repository is public).

**Note:** the very first switch went to the wrong row (my selection counted the column heading), so « gerant » was online for a minute. His access was removed with « Retirer l'accès » (question: « Retirer l'accès en ligne de « gerant » ? Sa copie des données sera supprimée. Vos données restent ici. »).

## 5. The rest of the users screen

**Fixed (trivial):**
1. The role list was too narrow: « Administrateui ».
2. An administrator who is not the owner may not create an administrator, but the form started on « Administrateur ». Every « Ajouter » he pressed was refused with « Seul le propriétaire peut créer un administrateur » until he changed the role. The form now starts on « Ressources humaines » for him.
3. Three sentences were in French only, also on an Arabic screen: « Utilisateur créé. », « Supprimer cet utilisateur ? », « Connexion activée… / désactivée ». The window's title « Utilisateurs & accès » was French in Arabic too. All four now follow the program's language.

**Named, not touched:**
4. **The joining code opens below the person's row, under the bottom edge of the list.** With 3 users you must scroll the list to see it. The window can be enlarged.
5. **No screen to change one's own password.** A reset marks the user « must change at next sign-in », but nothing ever asks him: amina signed in with the temporary password and was never asked to choose her own.
6. Yes / No in the questions follow Windows' language, not the program's (known since 1.59.0).
7. The line under the list shows either the user count or the last action (« Utilisateur créé. »), not both. In Arabic the count reads « 3 مستخدم » (no plural).
8. The left menu buttons and « Se déconnecter » have no accessible name: a screen reader says nothing. Program-wide.
9. Switching a user online asks nothing first. It takes ~24 s the first time with no sentence other than the wait cursor.
10. The administrator's own account can be put online (it uses the seat).

## 6. Checks on the final installer (local build, before publishing)

| Check | Result |
|---|---|
| Whole solution, Release, clean | 0 errors, the same 5 old warnings (DevExpress ×2, CS0108 ×2 shown twice by the summary; 0 new). Installer build: 0 warnings, 0 errors |
| Suite | 2241 passed, 0 failed (14 min 38 s) |
| Screen suite (incl. the 2 new password tests) | 31 passed, 0 failed, 1 skipped (the manual one, as before) |
| 22 reference payslips | fingerprint `a350e988…f0dc04` — identical to every release since 1.48.0 |
| Nine upgrade paths (1.44.0 → 1.48.0 data, each to schema 52) | 9 × ok, 36 payslips kept, money 120 000 = 120 000 |
| Same month on two copies | identical, and identical to 1.54/1.55 (18 succeeded, 2 skipped, 0 failed; brut 1 066 000,00, net 820 215,71) |
| Money balance | granted − deducted − remaining − written off = 0,00 |
| Last two screen fixes on this exact build | Arabic window title « OptiPaie PRO — المستخدمون والوصول »; the administrator (not owner) adds « rh2 » in one press, role « الموارد البشرية » (screen 33) |

MSI built locally: `6f74a9b1…79bc94`, product version `1.60.0+9906a461…` (the local build carries the previous commit's id because it was built before committing; the published one is built by GitHub from the commit itself).

## 7. Publication

- Commit `317bc7b` pushed to main → GitHub built and published release **v1.60.0** (run 48551801623, success).
- Downloaded without signing in, into an empty folder (one network blip, retried):

| File | Size | SHA-256 downloaded = published |
|---|---|---|
| OptiPaie-PRO-Setup.exe | 159 366 704 | `5e64f059…6409cda` = yes |
| OptiPaie.PRO.msi | 23 683 072 | `48ee6f9e…f08548f` = yes |
| OptiPaie-PRO-Update.exe | 38 077 821 | `8b884454…41e2dc3d` = yes |

- The « latest » link gives the same Setup.exe (`5e64f059…`). The MSI inside the downloaded Setup.exe is byte-identical to the published MSI.
- Product version of the downloaded program: `1.60.0+317bc7be…`.
- **On that exact downloaded MSI:** nine upgrade paths 9 × ok (36 payslips kept, money 120 000 = 120 000), same month on two copies identical (and identical to 1.54/1.55), money balanced, 22 payslips `a350e988…` unchanged.
- **On screen, on that exact downloaded build:** the administrator created « compta1 » with the typed password `Bilan-2026!` → « تمّ إنشاء المستخدم. » (screen 40).
- Announced (Announce update, run 48555217136, success): `version.json` on main = 1.60.0. The public address the program reads (`raw.githubusercontent.com/gmao4m/optipaie-pro/main/version.json`) served 1.60.0 at 14:25:33, about 4 minutes after the announcement. The update link resolves to the 38 077 821-byte Update.exe.
