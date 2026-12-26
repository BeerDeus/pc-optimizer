# PC Optimizer

Comprendre pourquoi un PC est lent, libérer de la place et déplacer ses fichiers vers un autre disque, sans rien perdre. Application Windows 10 et 11 (64 bits), en français.

- **Diagnostic** : disques, mémoire, processeur, programmes gourmands, et un verdict franc, y compris quand la cause est matérielle.
- **Espace disque** : carte des dossiers, gros fichiers, fichiers anciens, doublons. Lecture seule.
- **Nettoyage** : fichiers temporaires, caches, Corbeille, anciennes versions de Windows. Rien d'irréversible n'est coché d'avance.
- **Déplacement** : Documents, Images, Vidéos et autres dossiers, copiés, relus, puis retirés de C: seulement après votre confirmation.
- **Démarrage et historique** : choisir ce qui se lance avec Windows, revoir et annuler ce qui peut l'être.

100 % local : aucun compte, aucun réseau, aucune télémétrie.

## Installer

1. Téléchargez `PCOptimizer.exe` depuis les [Releases](https://github.com/BeerDeus/pc-optimizer/releases) et placez-le seul dans un dossier.
2. Comparez son empreinte avec celle de la Release : `Get-FileHash .\PCOptimizer.exe` dans PowerShell.
3. Lancez-le. Le fichier n'est pas signé : Windows SmartScreen peut afficher un avertissement.

L'application démarre sans droits administrateur et ne demande l'accord de Windows que pour les actions qui l'exigent.

> Les versions 0.x sont des pré-versions : gardez une sauvegarde de vos fichiers importants avant de nettoyer ou de déplacer.

## Développer

Voir [CLAUDE.md](CLAUDE.md) (architecture, commandes, règles de sécurité), [docs/DESIGN.md](docs/DESIGN.md), [docs/DEPLACEMENT.md](docs/DEPLACEMENT.md), [docs/SECURITY.md](docs/SECURITY.md) et [docs/TESTS-MANUELS.md](docs/TESTS-MANUELS.md).
