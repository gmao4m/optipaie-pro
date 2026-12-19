# Format officiel de la DAS — ce que dit la CNAS, vérifié le 19/12/2026

**Source :** CNAS, « Guide TELE-DECLARATION », https://teledeclaration.cnas.dz/pdf/Guide%20TELE-DECLARATION.pdf
(66 pages, créé le 29/07/2021, toujours servi et lié depuis la page d'accueil du portail le 19/12/2026 ;
sha256 `1b37da0c…0020`). Format : pages 34 à 37. Contrôles du portail : pages 41 et 42.

La DAS = deux fichiers TXT déposés sur le portail, qui répond par un rapport d'erreurs ou un accusé de réception.

| Entête, guide officiel | Largeur | Notre fichier |
|---|---|---|
| N° employeur / type / année / centre payeur | 10 / 1 / 4 / 5 | identique |
| Dénomination / raison sociale / adresse | 30 / 30 / 50 = **110** | 109 espaces : les 4 totaux de trimestre commencent une colonne trop tôt |
| Totaux T1 à T4, total annuel | 5 × 16 | même largeur ; le total annuel est à sa place |
| Nombre de travailleurs | 6 | identique |
| **Ligne** | **216** | 221 (5 espaces de plus à la fin) |

| Détail, guide officiel | Largeur | Notre fichier |
|---|---|---|
| Employeur / année / ligne / NSS / nom / prénom / naissance | 10 / 4 / 6 / 12 / 25 / 25 / 8 | identique |
| Par trimestre : durée / unité / **salaire** | 3 / 1 / **10** | 3 / 1 / **7 + 3 espaces** |
| **Total annuel** | **12** | **8 + 4 espaces** |
| Entrée / sortie / observation | 8 / 8 / 20 | identique |
| Dernier caractère | absent du guide | « 0 » |
| **Ligne** | **194** | 195 |

Unité de durée : M (mois), J (jours), H (heures). Nous écrivons toujours H.

**Le guide ne dit pas :** l'alignement, le remplissage (espaces ou zéros), la fin de ligne, ni ce que le portail tolère.

## Verdict : on ne peut pas être sûr
- Nos fichiers reproduisent deux fichiers réels de 2021, pas le guide.
- Certain : le programme refuse de produire le fichier si un salarié dépasse 99 999,99 DA dans un trimestre
  (environ 33 000 DA par mois), alors que le champ officiel va jusqu'à 99 999 999,99 DA.
- **Aucun changement de format n'est livré** tant qu'il n'y a pas de réponse.

## À obtenir
1. Les deux fichiers DAS 2025 d'un employeur, acceptés en janvier 2026, avec leur accusé de réception
   (idéalement avec un salaire au-dessus de 100 000 DA par trimestre). Auprès d'un client ou de son comptable.
2. Une réponse écrite de l'agence CNAS : alignement et remplissage, longueur de ligne et « 0 » final, M ou H,
   nom et adresse vides acceptés ou non, code du centre payeur.
3. À défaut : un premier dépôt accompagné, avec l'accusé ou le rapport d'erreurs.

Siège : 021.91.36.00, celluleecoutecommunication@cnas.dz. Agence d'Alger : 021.43.88.51, celluleecoutealger@cnas.dz
(annuaire cnas.dz, modifié le 29/04/2025). Échéance : 30 jours après la fin de l'année (loi 83-14, art. 14).

## Pour élargir les montants, il faut changer ces valeurs ENSEMBLE
Salaire 7 → 10 **et** les 3 espaces qui suivent → 0 ; total annuel 8 → 12 **et** les 4 espaces → 0 ;
zone de l'entête 109 → 110 **et** l'espace avant le total annuel → 0. Changer seulement la largeur du salaire décale
tous les champs suivants.
