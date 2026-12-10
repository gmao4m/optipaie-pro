# Admin side — online subscriptions (proved 2026-12-10, real server, test licence only)

Screens (rendered by the test harness, not by running the admin program on this PC): `img/admin/`
— the « Abonnements en ligne » list, search, new subscription, the customer card, the warnings on « Tableau de bord »,
and every other section (licences, devices, device reports, reports, updates, audit) loading.

| Brief | What was done on the test licence | Seen |
|---|---|---|
| B1 one screen | list: customer · licence · places used/sold · end · state; search; customer card | `subscriptions-list.png`, `subscriptions-customer.png` |
| B2 warnings | ending within 30 days / ended / suspended, on the screen and on « Tableau de bord » | `dashboard-warnings.png` |
| B3 new | 1 place, 12 months → key → typed in the office → active | audit `module_key.generate`, `module.activate` |
| B3 add places | 1 → 3, same end date 10/12/2027, karim kept | audit `online.seats`; office « 3 من 3 » / « 3 sur 3 » |
| B3 renew | one key typed in the office: end 20/12/2026 → 20/12/2027, places 3 kept, users kept | audit `module_key.generate`, `module.activate` |
| B3 suspend / resume | office kept calculating, printing, saving; users read « abonnement terminé »; resume noticed in 4 min 11 s; data arrived once | audit `online.suspend`, `online.resume` |
| B4 sold vs connected | « places used / sold » and, per PC, last connection and size of the copy | customer card |
| B5 usage and cost | December: 133 counted calls, 1.4 MB received, 0.9 MB online storage, database 18.7 MB; Supabase free plan → server cost 0 DA; charge 1 500 DA per person per year | grey line on the screen |
| B6 attacks | expired, then the row deleted (see `04-journey-1.61.1.md`) | office opened, calculated, printed, saved both times |

Every admin button asks first and names the customer (confirmation text built from the customer's name in the admin code,
seen on the screenshots). Places can only go up: « Le nouveau nombre de places doit être plus grand que l'actuel (3). »

No WhatsApp or announcement text was written.
