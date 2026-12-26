# Plan

Légende : ✅ fait et vérifié par la CI · 🔧 en cours · ⬜ à faire

## Socle 🔧
- ✅ Solution, contrats Core, liste noire et ses tests
- 🔧 CI Windows : build, tests, captures, .exe unique, SHA-256
- ✅ Workflow de Release sur tag `v*`

## Reprise
Tout ce qui reste est décrit ici et dans `docs/reprise/RELECTURES.md`. Ordre conseillé :
1. CI verte avec l'interface de la phase 1 branchée ; relire les captures.
2. Corriger les relectures (perte de données, sécurité), puis relancer celle du moteur de déplacement.
3. Remplacer `DeepDataMerger` (App) par `DiskHealthEvaluator.Merge` (Core).
4. Ouvrir la PR (une seule, sur cette branche).
5. Écrans Espace disque, Nettoyage, Déplacement, Démarrage, Historique, et leur câblage (moteurs déjà fusionnés).
6. Relectures finales, puis tag `v0.9.0` (accord déjà donné pour cette pré-version).

État des moteurs : phases 1, 2, 3 et 5 fusionnées et testées sous Windows ; phase 4 fusionnée, voir la CI.

## Phase 1 : Diagnostic (lecture seule) 🔧
Critères d'acceptation :
- ⬜ Disques physiques, SSD/HDD, santé, volumes et lettres reliés au bon disque
- ⬜ RAM, CPU, GPU, uptime, version de Windows, températures si disponibles, « inconnu » sinon
- ⬜ Processus gourmands, programmes au démarrage
- ⬜ Verdict sans score, causes classées par impact, cause matérielle dite franchement
- ⬜ Export HTML et JSON sans donnée personnelle, testé
- ⬜ Écrans Accueil, Diagnostic, Paramètres ; clair et sombre ; captures relues
- ⬜ Aucune écriture hors du dossier de l'application et du rapport demandé

## Phase 2 : Analyse de C: (lecture seule) ⬜
- ⬜ Scan annulable, liens jamais suivis, hardlinks comptés une fois, fichiers en ligne jamais ouverts
- ⬜ Treemap, plus gros dossiers, gros fichiers, fichiers anciens
- ⬜ Doublons : taille → hash partiel → SHA-256. Consultation seulement

## Phase 3 : Nettoyage ⬜
- ⬜ 8 catégories avec taille, risque et explication ; rien d'irréversible coché (temporaires décochés)
- ⬜ Hibernation séparée, conséquences expliquées
- ⬜ Processus élevé à liste fermée ; suppression par handle
- ⬜ Blocage si disque en mauvaise santé

## Phase 4 : Déplacement ⬜
- ⬜ Dossiers connus, fichiers et dossiers choisis, jeux Steam/Epic guidés
- ⬜ Avertissements sur la cible ; OneDrive bloqué et expliqué
- ⬜ Journal avant chaque étape ; crash simulé à CHAQUE étape, puis reprise et rollback sans perte
- ⬜ Dates, attributs, ACL, flux, chemins longs préservés

## Phase 5 : Démarrage, historique, finitions ⬜
- ⬜ Activer/désactiver au démarrage, réversible
- ⬜ Historique, annulation en un clic quand elle est possible
- ⬜ Rapport avant/après

## Avant livraison ⬜
- ⬜ Relectures croisées : perte de données, sécurité, interface
- ⬜ CI verte, captures relues
- ⬜ Pré-version `v0.9.0`

## Décisions
| Sujet | Décision |
|---|---|
| PR | Une seule, ouverte à la fin de la phase 1 puis enrichie |
| Fichiers temporaires | Décochés par défaut (suppression définitive) ; bouton « Sélection conseillée » |
| Doublons | Consultation seulement, ouverture de l'emplacement |
| Cible de déplacement | NTFS ou ReFS seulement : les autres formats perdent droits et flux |
| Windows.old | Supprimé par notre propre moteur par handle, testable, plutôt que par cleanmgr |
| Conflit de nom | Jamais de fusion de dossiers : « nom (2) » |
