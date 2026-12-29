# Pointeuse ZKTeco K40 (écran « Prol.Entrée ») — OptiraRH PRO

## Réponse courte

- **Oui, le programme lit la K40 directement, sans connecteur.** Le bouton est dans « Pointage » → « Lier une pointeuse ».
- **Preuve sur un vrai appareil (29/12/2026, un client, version 1.66.2)** : K40/ID, micrologiciel « Ver 6.60 Sep 19 2019 »,
  port 4370, lecture en **4,98 s** : **16 personnes, 20 232 pointages** (du 03/12/2020 au 29/12/2026), décalage d'horloge
  0 minute, 0 erreur. Le programme a fermé la connexion à la fin (EXIT → accepté).
- **Rien d'autre à installer.** Pas de logiciel ZKTeco, pas de SDK, pas de pilote.

## Ce que fait le programme (vérifié dans le code)

| Point | Où | Ce qui se passe |
|---|---|---|
| Liaison réseau | `ZkClock.cs`, `ClockVariants.cs` | Port 4370 par défaut. 8 variantes du protocole (4 en TCP, 4 en UDP) ; celle qui marche est retenue pour la fois suivante (la K40 du client : « tcp/checksum-before/buffered »). |
| Une seule connexion à la fois | `ZkClock.cs` (`Disconnect`) | À la fin de chaque lecture, le programme envoie EXIT puis ferme la connexion, **même en cas d'erreur ou d'annulation** (toute erreur est attrapée avant `Disconnect`, et la mise à l'heure ferme dans un bloc `finally`). Il ne garde jamais la pointeuse occupée. Si un autre logiciel l'occupe, l'écran dit « Occupée par un autre programme — réessayez dans une minute ». |
| Fichiers par clé USB | `ClockFiles.cs` | `attlog.dat`, `1_attlog.dat`, `<numéro de série>_attlog.dat` / `.txt`, `AGL_001.TXT`, `GLOG.TXT`, et tout fichier texte ou Excel dont on indique les colonnes. |
| Bibliothèque | — | Lecteur écrit pour OptiraRH PRO. Ni le SDK officiel ZKTeco (pas de licence de redistribution), ni pyzk (GPL). |
| Personne inconnue | `TimeClockService.cs` | Un pointage dont le numéro ne correspond à aucun salarié **est gardé** et listé ; l'utilisateur choisit « Attribuer », « Nouveau salarié » ou « Ignorer ». Rien n'est jeté. |
| La pointeuse elle-même | — | Rien n'est supprimé ni modifié sur l'appareil, sauf si l'utilisateur appuie lui-même sur « Mettre l'heure à jour ». |

## Les étapes pour le client (français)

**Sur la pointeuse** (une seule fois) :
1. Appuyez sur **M/OK** (Menu) → **Comm.** → **Réseau** (ou **Ethernet**).
2. Notez l'**Adresse IP** (par exemple 192.168.1.201). Elle doit être dans le même réseau que le PC.
3. Vérifiez **Port = 4370**.
4. Dans **Comm.** → **Connexion PC** (ou **Sécurité**), vérifiez **Mot de passe (Comm Key) = 0**. S'il y a un autre nombre, notez-le.

**Dans OptiraRH PRO** :
1. Cliquez **« Pointage »**, puis **« Lier une pointeuse »**.
2. Cliquez **« Rechercher sur le réseau »**. Si la pointeuse n'apparaît pas, cliquez **« Taper l'adresse »** et tapez l'adresse IP notée.
3. Laissez **« Code : 0 »**, sauf si vous avez noté un autre nombre.
4. Cliquez **« Essayer »**, puis **« Lier »**. Le message « Pointeuse liée. Elle sera retrouvée automatiquement la prochaine fois. » s'affiche.
5. Cliquez **« Lire toutes les pointeuses »**. Le message « N personnes, N pointages lus. Rien n'est encore enregistré. » s'affiche, avec la liste.
6. Vérifiez qui correspond à qui (« Confirmer », « Attribuer », « Ignorer »), puis gardez.

**Sans réseau** : sur la pointeuse, **Menu → Clé USB → Télécharger les pointages**. Dans le programme, **« Fichier (clé USB) »** et choisissez le fichier.

## الخطوات للزبون (بالعربية)

**على جهاز البصمة** (مرة وحدة برك):
1. اضغط على **M/OK** (القائمة) ← **Comm.** ← **Réseau** (أو **Ethernet**).
2. اكتب **عنوان IP** (مثلا 192.168.1.201). لازم يكون في نفس الشبكة تاع الحاسوب.
3. تأكد بلي **Port = 4370**.
4. في **Comm.** ← **Connexion PC** (أو **Sécurité**)، تأكد بلي **الرمز (Comm Key) = 0**. إذا كان رقم آخر، اكتبو.

**في البرنامج**:
1. اضغط على **« الحضور »**، من بعد **« ربط جهاز البصمة »**.
2. اضغط على **« البحث في الشبكة »**. إذا ما بانش الجهاز، اضغط على **« كتابة العنوان »** واكتب عنوان IP.
3. خلّي **« الرمز: 0 »**، إلا إذا كتبت رقم آخر.
4. اضغط على **« تجربة »**، من بعد **« ربط »**. تبان الرسالة « تم ربط الجهاز. سيُعثر عليه تلقائيًا في المرة القادمة. »
5. اضغط على **« قراءة كل الأجهزة »**. تبان الرسالة « تمت قراءة N شخصًا و N تسجيلًا. لم يُحفظ أي شيء بعد. » مع القائمة.
6. شوف شكون يقابل شكون (« تأكيد »، « ربط »، « تجاهل »)، ومن بعد احفظ.

**بلا شبكة**: في الجهاز، **Menu ← Clé USB ← Télécharger les pointages**. في البرنامج، **« ملف (مفتاح USB) »** واختار الملف.
