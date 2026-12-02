# Publishing OptiPaie PRO 1.50.0: what you do, in order

**Read this first.** Pushing to `main` **is** publishing. The `release.yml` workflow does three things on its own:

- it builds the installer;
- it creates the GitHub release `v1.50.0`, marked « latest »;
- it rewrites `version.json` with the raw list of commits.

Clients see the update the next time they open the program.

## Before you push

1. **Real install done and verified (Step 8 of the report).** Do not go further if it was not.
2. **Licence keys (Step 6).** Void the exposed keys in the admin console *before* the repository draws more eyes. Then remove the batch files from the repository:
   - `backend/admin/register-batch-30.sql`
   - `backend/admin/licenses-batch-30.pdf`
   - `backend/admin/print-licenses.html`

   Deleting them does not erase them from the public history; voiding the keys is what protects you.
3. **Back up your own data folder.** Copy `%AppData%\OptiPaie DZ` to a USB key.

## Publish

4. Push `main`. If `gh` answers 403, see [[git-push-auth-setup]]: the active account is not `gmao4m`.

   ```powershell
   git push origin main
   ```

5. Wait for the « release » workflow to finish **green** on GitHub (Actions tab). A red guard means no release was made. Stop and send me the log.

6. **Check the download like a client would** (no login). The file must download, and its size must match the GitHub asset:

   ```powershell
   curl.exe -sL -o "$env:TEMP\check-update.exe" https://github.com/gmao4m/optipaie-pro/releases/latest/download/OptiPaie-PRO-Update.exe
   ```

7. **Replace the text the workflow wrote.** It wrote the commit list.
   - **GitHub release page:**

     ```powershell
     gh release edit v1.50.0 --repo gmao4m/optipaie-pro --notes-file docs/CHANGELOG-1.50.0-ar.md
     ```

   - **`version.json`:** paste the content of `docs/release-1.50.0/version.json.ready` into `version.json`. Commit it with a message that ends with `[skip ci]`, so it does not start a new release, then push.

8. Wait 5 minutes (GitHub's cache), then check that `version.json` on `main` says `1.50.0`:

   ```powershell
   gh api -H "Accept: application/vnd.github.raw" "repos/gmao4m/optipaie-pro/contents/version.json?ref=main"
   ```

## Announce

9. Send `docs/release-1.50.0/ANNONCE-WHATSAPP-DARIJA.md` on WhatsApp.
10. Send `docs/release-1.50.0/GUIDE-SLF-DARIJA.md` with its images to the accountants who ask how it works.

## If something goes wrong after publishing

- **Stop new updates.** Put the previous `version.json` back (1.48.0), commit with `[skip ci]`, and push. Clients already updated stay on 1.50.0.
- **A client must go back.** Follow « Revenir en arrière » in `REPORT.md`:
  1. uninstall 1.50.0;
  2. install the old Setup.exe;
  3. Paramètres → « Restaurer une sauvegarde » → the file `pre-migration-v…` in `%AppData%\OptiPaie DZ\Backups`.

  Never stay on the old program without restoring. See the report for why.
