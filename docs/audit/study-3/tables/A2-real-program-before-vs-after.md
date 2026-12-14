
**normal** – seconds, 1.63.0 → fixed

| action | 10 emp | 50 emp | 100 emp | 200 emp |
|---|---:|---:|---:|---:|
| cold start until the window answers (median of 4) | 1.89 → 1.80 | 1.95 → 1.92 | 2.09 → 1.87 | 2.29 → 1.95 |
| open: Tableau de bord | 0.30 → 0.23 | 0.22 → 0.27 | 0.45 → 0.31 | 0.80 → 0.48 |
| open: Tableau de bord (second visit) | no menu → 0.20 | 0.45 → 0.45 | 0.54 → 0.45 | 0.80 → 0.67 |
| open: Employés | 0.14 → 0.23 | 0.34 → 0.23 | 0.41 → 0.26 | 0.31 → 0.29 |
| open: Gestion du pointage | no menu → 0.33 | 0.75 → 0.39 | 1.30 → 0.39 | 2.64 → 0.38 |
| open: Gestion des congés | no menu → 0.67 | 0.97 → 0.94 | 0.98 → 0.92 | 1.17 → 0.83 |
| open: Prêts & avances | no menu → 0.44 | 0.82 → 0.69 | 0.94 → 1.01 | 1.60 → 1.19 |
| open: Suivi des avances | no menu → 0.20 | 0.44 → 0.48 | 0.55 → 0.50 | 0.76 → 0.60 |
| open: Paie | no menu → 0.27 | 0.27 → 0.27 | 0.36 → 0.30 | 0.28 → 0.22 |
| open: Archive | no menu → 0.30 | 0.46 → 0.30 | 0.83 → 0.31 | 1.30 → 0.20 |
| open: Rapports | no menu → 0.33 | 0.62 → 0.61 | 0.63 → 0.61 | 0.70 → 0.62 |
| open: Déclarations CNAS | no menu → 0.28 | 0.34 → 0.33 | 0.42 → 0.36 | 0.52 → 0.43 |
| open: Attestations CNAS (ATS/DRT) | no menu → 0.62 | 0.58 → 0.67 | 0.70 → 0.69 | 0.64 → 0.58 |
| open: Contrats & renouvellements | no menu → 0.39 | 0.75 → 0.73 | 0.81 → 0.75 | 0.80 → 0.79 |
| open: Attestations & certificats | no menu → 0.17 | 0.55 → 0.55 | 0.61 → 0.74 | 0.64 → 0.61 |
| open: Evaluation & promotions | no menu → 0.20 | 0.19 → 0.52 | 0.30 → 0.20 | 0.33 → 0.53 |
| open: Formation & cours | no menu → 0.22 | 0.22 → 0.27 | 0.27 → 0.23 | 0.25 → 0.30 |
| open: Biens & équipements | no menu → 0.20 | 0.60 → 0.58 | 0.67 → 0.77 | 0.64 → 0.86 |
| open: Recrutement | no menu → 0.11 | 0.09 → 0.11 | 0.11 → 0.17 | 0.17 → 0.14 |
| open: Entreprises | no menu → 0.11 | 0.09 → 0.06 | 0.11 → 0.08 | 0.17 → 0.14 |
| open: Utilisateurs | no menu → 0.20 | 0.09 → 0.16 | 0.19 → 0.19 | 0.16 → 0.17 |
| open: Paramètres | no menu → 0.16 | 0.14 → 0.27 | 0.17 → 0.20 | 0.17 → 0.22 |
| memory after every section: own MB / working set MB / highest MB | 66 / 107 / 135 → 101 / 149 / 188 | 127 / 173 / 206 → 128 / 175 / 208 | 121 / 168 / 217 → 113 / 161 / 209 | 123 / 170 / 233 → 126 / 173 / 208 |

Search, 160 letters typed one by one in the employee search:

- 10 employees: 1.63.0 = not run (menu lost earlier); fixed = keystrokes=160|medianMs=16|maxMs=377|responding=True|privateMB=85
- 50 employees: 1.63.0 = NOT RESPONDING at round 1 query 'B' - recovered after 120228 ms, responding=False, exited=False; fixed = keystrokes=160|medianMs=26|maxMs=440|responding=True|privateMB=92
- 100 employees: 1.63.0 = NOT RESPONDING at round 2 query 'BE' - recovered after 120002 ms, responding=False, exited=False; fixed = keystrokes=160|medianMs=31|maxMs=659|responding=True|privateMB=94
- 200 employees: 1.63.0 = NOT RESPONDING at round 1 query 'BE' - recovered after 120103 ms, responding=False, exited=False; fixed = keystrokes=160|medianMs=33|maxMs=348|responding=True|privateMB=94

**weak** – seconds, 1.63.0 → fixed

| action | 100 emp | 200 emp |
|---|---:|---:|
| cold start until the window answers (median of 4) | 2.13 → 2.02 | 2.50 → 2.23 |
| open: Tableau de bord | 0.45 → 0.33 | 0.74 → 0.53 |
| open: Tableau de bord (second visit) | 0.53 → 0.42 | 0.87 → 0.67 |
| open: Employés | 0.27 → 0.23 | 0.27 → 0.26 |
| open: Gestion du pointage | 1.36 → 0.39 | 2.79 → 0.37 |
| open: Gestion des congés | 1.03 → 1.00 | 1.12 → 0.76 |
| open: Prêts & avances | 0.89 → 0.89 | 1.22 → 1.07 |
| open: Suivi des avances | 0.55 → 0.45 | 0.52 → 0.46 |
| open: Paie | 0.30 → 0.27 | 0.33 → 0.33 |
| open: Archive | 0.64 → 0.20 | 0.92 → 0.24 |
| open: Rapports | 0.64 → 0.64 | 0.71 → 0.66 |
| open: Déclarations CNAS | 0.40 → 0.33 | 0.45 → 0.42 |
| open: Attestations CNAS (ATS/DRT) | 0.64 → 0.61 | 0.63 → 0.58 |
| open: Contrats & renouvellements | 0.76 → 0.68 | 0.80 → 0.73 |
| open: Attestations & certificats | 0.61 → 0.62 | 0.58 → 0.64 |
| open: Evaluation & promotions | 0.28 → 0.23 | 0.27 → 0.28 |
| open: Formation & cours | 0.27 → 0.23 | 0.27 → 0.23 |
| open: Biens & équipements | 0.59 → 0.55 | 0.61 → 0.58 |
| open: Recrutement | 0.11 → 0.11 | 0.15 → 0.11 |
| open: Entreprises | 0.08 → 0.11 | 0.11 → 0.08 |
| open: Utilisateurs | 0.17 → 0.17 | 0.22 → 0.20 |
| open: Paramètres | 0.17 → 0.20 | 0.27 → 0.20 |
| memory after every section: own MB / working set MB / highest MB | 106 / 154 / 214 → 121 / 170 / 205 | 121 / 168 / 227 → 123 / 170 / 218 |
