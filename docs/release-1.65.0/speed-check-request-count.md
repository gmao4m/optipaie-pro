# Why the speed check's request count went up (and what was done)

**One line:** the program does not send more requests, it sends fewer; the check was counting the dashboard's background
reads on whichever screen was being measured when they arrived.

The dashboard loads its figures in the background so the window opens at once. The check counted the requests that
arrived *during* an action. Depending on the speed of the PC, the dashboard's reads fell on « main window », « dashboard »,
« employee list » or « attendance ».

Proof: the same company (100 employees, one year), the same PC, two passes per run. « Old » is the code of the old
baseline (commit adf76a4), « new » is 1.65.0.

| Action | Old program, run 1 | Old program, run 2 | Old, fixed check | New, fixed check |
|---|---:|---:|---:|---:|
| Main window | 736 / 427 | 749 / 418 | 1243 / 1243 | 776 / 776 |
| Dashboard | 757 / 1178 | 745 / 1271 | 1215 / 1215 | 748 / 748 |
| Employee list | 610 / 732 | 515 / 772 | 20 / 20 | 20 / 20 |
| Attendance | 382 / 121 | 481 / 26 | 25 / 25 | 24 / 24 |
| Advances & loans | 1478 | 1478 | 1478 | 32 |
| **Everything the check does** | **16 758** | **16 763** | **16 776** | **13 935** |

- The old program disagreed with itself from one run to the next; with the fixed check every pass gives the same number.
- The check now waits, after the clock has stopped, for the background reads and counts them on the screen that asked.
- The baseline (`tests/OptiPaie.UiTests/Speed/speed-baseline.csv`) was updated with these stable counts. Its seconds are
  unchanged: they come from the GitHub machine.
- The check was **not** bypassed, and its limits are the same.
