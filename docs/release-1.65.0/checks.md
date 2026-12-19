# 1.65.0 — release checks

Published and announced 2026-12-19. Build: commit d8b756a, GitHub run 50456078441.

## Before publication (GitHub, every step blocking)

Suite, screen tests, speed check at 100 employees, 40-click check (with and without graphics acceleration), menu check at
every height and scaling, installer, public download: all green.

- Clean build: 0 errors, 5 warnings (the same five as 1.64.4).
- Suite: 2 291 passed, 0 failed.
- Speed check: passed. Why its request count had gone up, with the proof: [speed-check-request-count.md](speed-check-request-count.md).
- Arabic screens: 84 read, 0 show French. The check itself was blind to the program's own evaluation criteria until this
  release: with the fix taken out it now finds 5 French words.

Two things that happened on the way:

- Running ALL screen tests in one single process failed two of them, on two runs (names recorded on the second: « a screen did not answer for 20 s » in the speed
  check, « unable to open database file » in the menu check). The release runs each of these checks alone; run alone on the same
  build they pass (speed 2 min 13 s, menu 29 min, clicks 1 min 50 s). The menu failure comes from a loans screen left behind by
  an earlier test whose data folder was already deleted. For the 20 s one, the same kind of leftover is the likely cause, not proven.
- A first build (run 50448984704) was stopped on purpose: the book pictures showed « Créer un propriétaire » on an online
  user's PC. See below.

## Fixed during the book pictures

- **An online user's PC offered « Créer un propriétaire » (1.63.0 to 1.64.4).** His copy never carries the office's account, so
  the menu took it for data without an owner. Read in the code: his copy holds only what his role may see, and the office checks
  each save against its own list of roles, so nothing could be seen or forced through. The button no longer shows on that PC; it
  stays on the office PC.
- « Changer mon mot de passe » was cut in the menu: whole now.
- **Still open:** on his PC, the notice « subscription ended » now shows whole in Arabic, but in French it is still cut after
  « L'abonnement en ligne de l'entreprise est… » on a 1366 px wide window (MaxHeight 34 in MainWindow.xaml is too small for two
  French lines). The whole sentence shows when the mouse rests on it, and when he tries to save.

## On the published file (downloaded without an account, as a customer)

- Setup.exe, Update.exe and the MSI: sha256 equal to the ones GitHub records. The MSI contains 1.65.0+d8b756a.
- 9 upgrade paths: ok (schema 53, 36 payslips each, 120 000 = 120 000).
- Same month on two copies: identical, and equal to 1.54/1.55. Money balance: 0.00.
- 22 reference payslips: a350e988…, unchanged.
- **Sign-in check: 76 pass, 0 fail**, the same as 1.63.0 on every row.
- 200 employees, search in the list: 160 keystrokes, median 46 ms, longest 481 ms, the window always answers.
- 12 months with an unpaid absence: all closed and printed (48 PDFs), equal to the dinar.
- Served: version.json says 1.65.0, both download links answer without an account, checksums equal.

### The sign-in misses seen before

On a local build of 1.65.0 the check reported one « no window » (from 1.45.0, data without an account): 75 pass, 1 fail. This time
it had written down what it saw: the window existed, had its title and answered, and the program's own log says the main
window was shown 9 s earlier; only Windows' list of windows came back empty. So that one was the measuring tool. The tool now
asks again when, and only when, the program has a window, and writes each case down; the run above on the published file never
needed it. The single miss of 1.64.4 has the same shape, but nothing was written down that time, so it stays unproven.

## The two guide books

- 59 pictures in each book, all retaken on 1.65.0 except the payslip page itself (a PDF page, the same French one in both books),
  every one looked at. The online chapter has the same 16 pictures in both books, taken on the published file.
- Privacy check: every picture of both books, the logo and the 52 chapter texts, 0 refused. It reads the picture itself and
  looks for: licence keys, offline codes, joining/transfer/recovery codes, device ids, e-mails, this PC's name and Windows
  user, usual PC names, IP addresses, user folders, and any picture in which nothing can be read. It first tests itself on 9 planted
  examples at two sizes.
- The online chapter was taken against the project's own test server on this PC, with demo data: no licence was created, none
  was touched, and the licence server was never called.
