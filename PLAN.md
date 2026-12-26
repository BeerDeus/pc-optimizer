# Plan

État de la version **0.9.0** (pré-version). « Fait » veut dire : codé, relu et vérifié par la CI Windows. Rien n'a encore été essayé sur un vrai PC : voir [docs/TESTS-MANUELS.md](docs/TESTS-MANUELS.md).

| Phase | Contenu | État |
|---|---|---|
| Socle | Solution, liste noire testée, CI Windows, `.exe` unique, SHA-256, attestation, essai automatique du vrai `.exe` | fait |
| 1. Diagnostic | Disques, SMART, matériel, processus, démarrage, verdict sans score, export HTML et JSON sans donnée personnelle | fait |
| 2. Espace disque | Analyse annulable, carte, gros fichiers, fichiers anciens, doublons ; lecture seule | fait |
| 3. Nettoyage | 8 catégories, mise en veille prolongée, point de restauration, processus administrateur à liste fermée | fait |
| 4. Déplacement | Dossiers Windows, fichiers et dossiers choisis, journal avant chaque étape, reprise et retour, jeux guidés | fait |
| 5. Finitions | Démarrage réversible, historique, annulation, rapport avant/après | fait |

## Critères d'acceptation permanents
- Aucune action sans simulation, récapitulatif et confirmation ; rien d'irréversible coché d'avance.
- Coupure simulée à chaque écriture d'un déplacement, puis reprise et retour, sans perte.
- Aucun avertissement de compilation, aucun test ignoré pour passer au vert.
- Captures de chaque écran relues, clair, sombre et contraste élevé.

## Avant la version 1.0
- [ ] Passer tous les tests manuels sur de vrais PC (Windows 10 et 11, SSD et disque dur, OneDrive, compte standard).
- [ ] Santé du disque recontrôlée aussi au moment du nettoyage, pas seulement à la simulation.
- [ ] Reprise d'un déplacement : type `ConfirmedPlan` exigé aussi par le service.
- [ ] Recopier une protection contre les autres comptes sur le nouveau disque, au lieu de seulement avertir.
- [ ] Limiter l'âge des journaux et permettre d'effacer l'historique.
- [ ] Double clic sur deux actions pendant une simulation lente : ignorer le second au lieu d'afficher une erreur.
- [ ] Rapport avant/après : inclure les nettoyages interrompus après de vraies suppressions.
- [ ] Interface : apostrophes et espaces insécables, groupe « Thème » annoncé par les lecteurs d'écran, barre de défilement plus large à 200 %.
- [ ] Essai automatique : surveiller le réseau pendant tout l'essai, processus administrateur compris.
- [ ] Mesurer et accélérer l'analyse de C: (6 min 30 sur la machine de CI, très chargée en petits fichiers).
- [ ] Signature de code, pour éviter l'avertissement SmartScreen.

## Décisions
| Sujet | Décision |
|---|---|
| Fichiers temporaires | Décochés par défaut (suppression définitive) ; bouton « Sélection conseillée » |
| Doublons | Consultation seulement |
| Cible de déplacement | NTFS ou ReFS seulement : les autres formats perdent droits et flux |
| Windows.old | Supprimé par notre moteur par handle, testable, plutôt que par cleanmgr |
| Conflit de nom | Jamais de fusion ni d'écrasement : « nom (2) » |
| Retour en arrière | Refusé si plus d'un original sur vingt manque : la copie, plus complète, reste en service |
