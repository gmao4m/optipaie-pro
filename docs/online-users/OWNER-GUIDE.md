# Selling online users — the owner's page

Everything happens in the admin program, screen **« 🌐 Abonnements en ligne »** (left menu, under « Licences »).
**Since 1.66.0 the everyday way is one button: « Licences » → « Nouvelle clé en ligne » — see [CLE-EN-LIGNE-AR.pdf](CLE-EN-LIGNE-AR.pdf).
This page is the older way, per customer; it still works.**
Price: 2 000 DA per online user per year. Every button asks first and names the customer. Every action is written in the
customer's « Historique » (what, for whom, how many places, how many months, when, by whom).

The customer's own program **never stops** because of anything on this page: only his online users stop syncing.

## 1. Sell (a new customer)

1. « Abonnements en ligne » → **« + Nouvel abonnement »**.
2. Type part of the customer's name, licence key or e-mail → **« Chercher »** → click his line.
3. « Utilisateurs en ligne » (how many people besides the office) and « Mois » (12 for a year).
4. **« 3. Créer la clé »** → confirm → **« Copier »**. Send him the key.
5. He types it in his program: « Utilisateurs » → the online key button. Then he switches his users online there.

## 2. Renew

1. Click the customer's line (or his name in the orange warning at the top / on « Tableau de bord »).
2. Check « Utilisateurs » and « Mois » → **« Renouveler »** → confirm → **« Copier »** → send him the key.
3. The months are **added** to his current end date (renewing early loses nothing). Nothing to download, nobody joins again.

## 3. Add places (in the middle of the year)

1. Click the customer's line → « Nouveau total » (for example 3) → **« Ajouter des places »** → confirm.
2. Done on the server at once: same end date, the users he already has stay. He types nothing; his program sees it within 15 minutes, or at once if he closes and reopens it.
3. The confirmation shows the pro-rata price of the extra places for the days left.

## 4. Suspend (not paid) / resume

1. Click the customer's line → **« Suspendre (non-paiement) »** → confirm.
2. His online users stop syncing. His program, his licence and all his data keep working offline, forever.
3. Paid: same button, now **« Reprendre »**. His users go on by themselves, without a new code: his program notices within 15 minutes (4 min 11 s in the test), or at once if he reopens it.

## What the screen shows

- One line per customer, soonest end first: customer · licence · places used / sold · end · state (Actif / Expire bientôt / Expiré / Suspendu). Search box for the name.
- Orange warnings at the top (and on « Tableau de bord ») only when there is something to say: subscriptions ending within 30 days, ended, suspended — click a name to open him.
- For the selected customer: his online PCs (place, state, last connection, size of his copy) and his history.
- One grey line: this month's server calls and storage, the server cost in dinars, and what is charged.

## Do not

- Since 1.61.2 the number of places and the end date are also kept in a second place on the server (`online_seats_kept`). If a customer's online row is deleted by hand and added back, it comes back with the same places and the same end date (proved on a test licence: 5 places → row deleted → row re-added with no places given → 5 places, same end date). Still, prefer the buttons of this page.
  Use « Suspendre » instead.
