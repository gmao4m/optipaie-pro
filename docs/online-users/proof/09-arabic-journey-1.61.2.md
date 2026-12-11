# 1.61.2 — the five Arabic faults, fixed and driven on screen

Two sandbox copies of the 1.61.2 program on this PC, each with its own data folder (never the live one), on the real
licence server with my own test licence (deleted at the end): **o62** = the office (owner), **m62** = a brand-new PC.
Driven only through the program's own accessibility controls. Right-to-left captures come out mirrored and were turned
back. The join code is masked after its first group.

| # | Fault (1.61.1) | Now (1.61.2) | Screen |
|---|---|---|---|
| 1 | The new PC's first screen only in French | Two buttons at the top: « Français » / « العربية ». One press: the whole screen in Arabic, right to left, kept for the next opening. A PC already set to Arabic opens it in Arabic directly (o62 did). | ![](img/ar-1612/1a-first-screen-before.png) ![](img/ar-1612/1b-first-screen-arabic.png) |
| 2 | After joining, the PC opened in French even when Arabic was chosen | The language and theme of the PC are kept when the office's copy arrives. Office pressed « أسمح » → 7.5 s later the new PC reopened **in Arabic** (« تغيير كلمة المرور الخاصة بي »), then its main screen in Arabic. | ![](img/ar-1612/2c-office-allow.png) ![](img/ar-1612/2a-after-join-opens-in-arabic.png) ![](img/ar-1612/2b-member-main-arabic.png) |
| 3 | Month list of the payroll screen in French | « ديسمبر »; the list reads جانفي · فيفري · مارس · أفريل · ماي · جوان · جويلية · أوت · سبتمبر · أكتوبر · نوفمبر · ديسمبر. Same names on the 14 other screens with a month list. | ![](img/ar-1612/3a-payroll-month.png) ![](img/ar-1612/3b-month-list.png) |
| 4 | The lock sentence said « Administrateur » | Asked once, when the first user is switched online (« اسمك كما سيقرؤه زملاؤك على أجهزتهم »). Then Nadia, on the new PC, saving a payslip while the office is in « الأجور »: « **Mourad Test** يستعمل هذا القسم الآن. يمكنك الاطّلاع والطباعة. الحفظ مقفل إلى حين خروجه من القسم. » With no name typed: « المسؤول ». | ![](img/ar-1612/4a-owner-name-asked-once.png) ![](img/ar-1612/4b-lock-sentence-with-name.png) |
| 5 | The join box showed the code's five groups in reverse order | The code box is always left to right, in a fixed-width font: the five groups in the same order as on the office's screen. | ![](img/ar-1612/5-code-box-left-to-right.png) |

Tests added: `OnlineLinkTests.A_PC_set_to_Arabic_opens_the_online_copy_in_Arabic`.

**Still in French on these screens (not among the five, not changed in 1.61.2):** the pre-save review window
(« Revue avant émission », bilingual title), the attendance summary line on the payroll screen (« Présence : … »),
« Calcul à jour », the names of the pay lines (« Salaire de base », « Retenue sur avance ») and the bilingual
recovery-code window shown once at activation.
