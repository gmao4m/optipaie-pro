# Selling « Utilisateurs en ligne » — what you do in the admin console

The program and everything offline stay lifetime, as sold. The administrator's own PC is always free and never counted.
Each **additional** online user is paid: **1 500 DZD per user per year**.

## Make a key (N users, 12 months)

Either console does it; both call the same server function (`generate_online_key`).

- **OptiPaie PRO Admin (desktop):** Licences → open the customer's licence → card « Utilisateurs en ligne » →
  type the number of users (N) and the months (12) → **Générer la clé** → **Copier**.
  The card also shows what the customer has now: « 3 utilisateur(s) en ligne · jusqu'au 05/12/2027 ».
- **Web console (`admin/index.html`):** open the licence → « Clés d'activation de module » → module
  « Utilisateurs en ligne (par utilisateur, par an) » → N utilisateur(s) · 12 mois → Générer.

Price to ask: N × 1 500 DZD for 12 months.

## What the customer does

Users screen → switches a user to « Utilisateur en ligne » → the program asks for the key the first time.
Later keys (renewal, more places): the button « Renouveler ou ajouter des places » on the same screen.

## Rules the key carries (nothing is written in the program)

| Situation | What happens |
|---|---|
| New key while the subscription runs | The months are **added** to the current end date (renewing 30 days early loses nothing). The number of users becomes the key's N. |
| New key after the end | 12 months from today. Everything resumes; nobody joins again, nothing is downloaded again. |
| More places | Make a key with the new total (e.g. 5). It also adds its months: for « more places, same end date », make the key for the months you want to charge. |
| Fewer places than people already added | The last ones added wait (one calm sentence on their PC) and come back by themselves when a place is freed. |
| Switching a user off | Frees the place at once; give it to someone else without any new key. |
| End date passed | Online users stop syncing and see « renew ». The administrator keeps working offline, forever: data, reports, printing. |

The end date is the whole of that day in Algiers (23:59:59).
