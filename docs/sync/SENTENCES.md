# Sentences — every new or changed customer sentence (1.68.0)

All in French (the program's French resource, `src/OptiPaie.Localization/Resources/Strings.resx`); each also has its Arabic twin in `Strings.ar.resx`. `{0}` is filled by the program (a number, a name, a date). Payslips are not touched: always French.

No sentence shows an error code. A refusal always says what was **not** saved and what to do.

## Saved offline (no internet on his PC)

| Key | French |
|---|---|
| `Sync_Offline` | Hors ligne : vos saisies sont gardées sur ce PC |

## Saved while the owner's PC is closed

| Key | French |
|---|---|
| `Sync_OfficeClosed` | PC de l'administrateur fermé : vos saisies sont gardées et partiront dès qu'il s'ouvre |

## N items waiting

| Key | French |
|---|---|
| `Sync_WaitingOne` | {0} saisie en attente d'envoi |
| `Sync_WaitingMany` | {0} saisies en attente d'envoi |
| `Sync_WaitingHere` | {0} saisie(s) en attente ici |
| `Sync_TabWaiting` | Pas encore arrivé au bureau |
| `Sync_AndMore` | … et {0} autres |

## Delivery succeeded

| Key | French |
|---|---|
| `Sync_AllDelivered` | tout est arrivé au bureau |
| `Sync_LastDelivery` | dernier envoi réussi : {0} |
| `Sync_NothingWaitsLong` | Tout ce que vous avez saisi est arrivé au bureau. |
| `Sync_NothingWaits` | rien en attente |
| `Sync_LastApplied` | dernière saisie reçue : {0} |
| `Sync_Never` | jamais |

## A change refused, with the reason

| Key | French |
|---|---|
| `Sync_RefusedCount` | {0} refusée(s) : voir le détail |
| `Sync_TabRefused` | Refus et avertissements |
| `Sync_NothingRefused` | Aucun refus. |
| `Online_Busy_Refused` | L'administrateur ne vous a pas donné cette permission. Rien n'a été enregistré. |

## A conflict waiting

| Key | French |
|---|---|
| `Sync_DecisionsWaiting` | {0} en attente du choix de l'administrateur |
| `Sync_TabDecisions` | Décisions |
| `Sync_NoDecision` | Aucune décision en attente. |
| `Sync_Theirs` | Sa valeur : {0} — par {1}, le {2} |
| `Sync_Ours` | Valeur du bureau : {0} — par {1}, le {2} |
| `Sync_TakeTheirs` | Prendre la sienne |
| `Sync_KeepOurs` | Garder celle du bureau |
| `Sync_TookTheirs` | Sa valeur est enregistrée. |
| `Sync_KeptOurs` | La valeur du bureau est gardée. |

## Version mismatch

| Key | French |
|---|---|
| `Sync_Version` | versions différentes : rien n'est appliqué tant que les deux PC ne sont pas mis à jour |
| `Sync_VersionLong` | Les deux PC n'ont pas la même version du programme. Vos saisies sont gardées ici ; elles seront appliquées quand les deux PC auront la même version. |
| `Online_Busy_OtherVersion` | Les deux PC n'ont pas la même version du programme. Mettez à jour les deux. Rien n'a été enregistré. |

Since 2026-12-22 (the range rule, C2) a version difference no longer stops the exchange: only a save that names a table or column
this PC does not have yet waits, kept. These sentences name the version to install:

| Key / place | State | French |
|---|---|---|
| `Sync_VersionUpdate` | status strip, the office is newer | mettez à jour ce PC (version {0}) : rien n'est perdu |
| `Sync_VersionUpdateLong` | « Synchronisation » window, the office is newer | Le bureau a une version plus récente du programme. Installez la version {0} sur ce PC : Paramètres › Vérifier les mises à jour. Vos saisies sont gardées et partent quand même ; ce que le bureau a fait arrivera tout seul après la mise à jour. |
| `SyncWords` reason `version:<schema>:<program>` | office screen « Refus et avertissements », a member is newer | ce PC a une version plus ancienne que le poste qui a fait cette saisie : installez la version {version} (Paramètres › Vérifier les mises à jour). La saisie est gardée ; elle passera seule après la mise à jour |

`Sync_Version`, `Sync_VersionLong` and `Online_Busy_OtherVersion` are kept, untouched: they are still shown when the version
cannot be named (a file or a save older than 1.68.0).

## Clock far off

| Key | French |
|---|---|
| `Sync_ClockFar` | l'heure de ce PC est fausse |
| `Sync_ClockFarLong` | L'heure de ce PC est éloignée de plus de 5 minutes de l'heure réelle. Rien n'est perdu ni mis dans le désordre : l'ordre vient du serveur. Corrigez l'heure de Windows quand vous pouvez. |

## Seat expired with items still waiting

| Key | French |
|---|---|
| `Sync_EndedWaiting` | Abonnement en ligne terminé : nouvelle saisie arrêtée. Vos {0} saisies déjà faites sont gardées et partiront quand même. |
| `Online_Busy_Ended` | L'abonnement en ligne de l'entreprise est terminé. Rien n'a été enregistré : demandez à l'administrateur de le renouveler. |

## Month lease held by someone else

| Key | French |
|---|---|
| `Online_Busy_MonthLease` | La paie de ce mois est confiée à {0}. Rien n'a été enregistré : demandez à l'administrateur de vous confier le mois, ou de le reprendre. |
| `Sync_TabMonths` | Mois de paie |
| `Sync_LeaseHint` | Un mois de paie se calcule sur un seul PC à la fois. Par défaut c'est le PC de l'administrateur ; il peut confier un mois à un utilisateur en ligne, qui pourra alors le calculer même sans internet, puis le reprendre à tout moment. |
| `Sync_LeaseOffice` | Calculée sur le PC de l'administrateur |
| `Sync_LeaseHeld` | Confiée à {0} jusqu'au {1} |
| `Sync_LeaseGiven` | La paie de {0} est confiée à {1}. |
| `Sync_LeaseBack` | La paie de {0} revient au PC de l'administrateur. |
| `Sync_NeedsLine` | Il faut une connexion internet pour confier un mois. Réessayez dans un moment. |
| `Sync_PickUser` | Choisissez d'abord l'utilisateur en ligne. |
| `Sync_LeaseMonth` | Mois |
| `Sync_LeaseTo` | à |
| `Sync_LeaseDays` | jours |
| `Sync_LeaseGive` | Confier |
| `Sync_LeaseTakeBack` | Reprendre |

## Online only (Class C) refused offline

| Key | French |
|---|---|
| `Online_Busy_UsersOnline` | Les utilisateurs en ligne se modifient avec le PC de l'administrateur connecté. Rien n'a été enregistré : réessayez quand il est ouvert. |

## Export and import (USB)

| Key | French |
|---|---|
| `Sync_Export` | Exporter mes saisies (clé USB) |
| `Sync_Exported` | {0} saisie(s) exportée(s). Elles restent aussi sur ce PC jusqu'à l'accusé du bureau. |
| `Sync_ImportFile` | Importer un fichier (clé USB) |
| `Sync_Imported` | {0} saisie(s) importée(s). Celles déjà reçues ne sont pas appliquées une deuxième fois. |
| `Sync_ImportReceipt` | Importer l'accusé du bureau |
| `Sync_ReceiptImported` | Accusé importé : {0} saisie(s) confirmée(s) par le bureau. |
| `Sync_ExportReceipt` | Exporter l'accusé |
| `Sync_ReceiptExported` | Accusé exporté ({0} réponse(s)). Importez-le sur le PC de l'utilisateur en ligne. |
| `Sync_FileRefused` | Ce fichier n'a pas été accepté. |
| `Sync_FileFilter` | Fichier de synchronisation (*.optirasync)\|*.optirasync |

## Bin (30 days)

| Key | French |
|---|---|
| `Sync_TabBin` | Corbeille (30 jours) |
| `Sync_BinEmpty` | Rien n'a été supprimé par la synchronisation ces 30 derniers jours. |
| `Sync_DeletedBy` | Supprimé par {0}, le {1} |
| `Sync_Restored` | Remis en place. |
| `Sync_CannotRestore` | Impossible de le remettre seul : la fiche à laquelle il appartient n'existe plus. |

## Resend and repair

| Key | French |
|---|---|
| `Sync_Resend` | Renvoyer |
| `Sync_ResendAsked` | Envoi demandé. Le détail se met à jour dans un instant. |
| `Sync_Repair` | Réparer |
| `Sync_RepairAsked` | Réparation demandée : une copie du bureau arrive et vos données sont comparées fiche par fiche. Rien de ce que vous avez saisi n'est effacé. |
| `Sync_RepairOffice` | Réparation demandée à {0} PC connecté(s). Les autres vérifient tout seuls à leur retour. |

## Screen and owner view

| Key | French |
|---|---|
| `Sync_Title` | Synchronisation |
| `Sync_Open` | Synchronisation |
| `Sync_Online` | En ligne |
| `Sync_OptionOff` | Les utilisateurs en ligne ne sont pas activés sur ce PC. |
| `Sync_OfficeState` | Dernier échange réussi avec le serveur : {0} |
| `Sync_OfficeNoLine` | Pas de connexion au serveur pour le moment : rien n'est perdu, l'échange reprendra tout seul. |
| `Sync_Connected` | Connecté |
| `Sync_LastSeen` | Vu le {0} |
| `Sync_TabPeople` | Utilisateurs en ligne |
| `Sync_Refresh` | Actualiser |

## Refusal reasons (shown in « Refus et avertissements »)

Written by `SyncWords` (`src/OptiPaie.Services/Online/Sync/SyncWords.cs`), in French:

| Reason | French |
|---|---|
| No permission | vous n'avez pas la permission de modifier : *fiche* |
| Month lease (another PC) | la paie de ce mois a été calculée sur un autre PC (*nom*) |
| Month lease ended during the run | le mois confié à ce PC était terminé quand la paie a été faite : la paie de ce mois revient à l'administrateur |
| Version | les deux PC n'ont pas la même version du programme |
| Version (a newer program's save, 2026-12-22) | ce PC a une version plus ancienne que le poste qui a fait cette saisie : installez la version *X* (Paramètres › Vérifier les mises à jour). La saisie est gardée ; elle passera seule après la mise à jour |
| A linked record not arrived | une fiche liée n'est pas encore arrivée au bureau |
| Behind a decision (1.69.0) | touche la même fiche qu'une saisie qui attend la décision de l'administrateur : passera juste après sa décision |
| Decision: money | Montant modifié des deux côtés |
| Decision: delete against edit | Supprimé d'un côté, modifié de l'autre / Modifié d'un côté, supprimé de l'autre |
| Decision: same record twice | La même fiche créée deux fois |

## Sentences kept from earlier versions (not removed)

`Online_Busy_NoConnection` and `Online_Busy_AddOnly` describe the 1.54–1.67 behaviour (« vous pouvez ajouter, pas modifier »).
1.68.0 no longer shows them for an online user's saves (he saves offline freely), but they stay in the program untouched.

