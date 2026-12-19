# OptiPaie PRO — the user guide (French and Arabic)

Two separate books, each complete on its own:

- `out/OptiPaie-PRO-Guide-FR-<version>.pdf`
- `out/OptiPaie-PRO-Guide-AR-<version>.pdf`

## Rebuild both books (one command)

```powershell
powershell -ExecutionPolicy Bypass -File tools\GuideBook\build-guide.ps1
```

The version on the cover comes from the program's own version (`Directory.Build.props`), read at build time.
The build stops with an error if a chapter names a picture that is not in `images/`.

**Privacy check (always first).** `tools/GuideBook/check-pictures.ps1` reads EVERY picture in `images/` (Windows text
recognition, three sizes, three languages) and every chapter file, and no book is built while one is refused. It looks for:
a licence key, an offline code, a joining / transfer / recovery code, a device id, an e-mail that is not `...@exemple.dz`,
this computer's name and Windows user, any `DESKTOP-` / `LAPTOP-` name, an IP address, a `C:\Users` folder, and a picture in
which nothing could be read. It first draws its own test pictures with invented private data and stops if it misses one.

## Where things are

| What | Where |
|---|---|
| Cover, contents, the « I want to… » list, the words used by the layout | `fr/00-book.txt`, `ar/00-book.txt` |
| One file per chapter | `fr/10-…txt` … `fr/50-annee.txt` (same names in `ar/`) |
| Pictures (taken from a sandbox copy of the program, demo company only) | `images/fr/`, `images/ar/`, `images/logo.png` |
| The program that lays out the PDF (QuestPDF, the engine the payslips use) | `tools/GuideBook/` |
| What the guide work found wrong in the program (not fixed) | `faults-found.md` |

## Chapter file format

```
@part Première partie | La première heure      (starts a part: a full green page)
@chapter Votre entreprise
@feature company-create | Créer votre entreprise
what: one sentence
why: why it matters to the business
1. a numbered step, every button written « exactly » as on screen
img: picture-name | caption under the picture
text: a free sentence
watch: one real trap (printed in the « Attention » box)
terms: words for the index; separated; by semicolons
q: / a:   question and answer (Part Four)
| a | table | row |   (Part Five)
```

The Arabic files use the program's Arabic labels. The Arabic text is simple Modern Standard Arabic, like the program's own screens.
