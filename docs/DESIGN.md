# Design de PC Optimizer

Référence unique de l'interface. Toute couleur, taille ou formulation vient d'ici.

## Intention

Un outil calme et franc : il dit ce qu'il voit, ce qu'il ne sait pas, et ce qui va se passer avant d'agir.

- **L'élément signature est la « jauge de disque »** : une barre large et épaisse, un segment par usage, la taille libre écrite en grand à côté. Elle apparaît sur l'accueil, l'espace disque, le nettoyage (avec la part récupérable) et le déplacement (avant → après). Tout le reste est discret.
- Une couleur d'accent, vert sapin, réservée à l'action et à la sélection. Pas de dégradé, pas d'ombre portée sur les cartes, pas d'illustration.
- Pas de score, pas de compteur d'erreurs, pas de point d'exclamation, pas d'incitation.

## Palette

Clés XAML `Brush.<Nom>` dans `Themes/Light.xaml` et `Themes/Dark.xaml`. Aucune couleur ailleurs.

| Clé | Clair | Sombre | Usage |
|---|---|---|---|
| Background | `#F4F6F5` | `#121917` | Fond de la fenêtre et de la navigation |
| Surface | `#FFFFFF` | `#1B2422` | Cartes, champs |
| Raised | `#EBEFED` | `#26312E` | Survol, rails des jauges, lignes alternées |
| Border | `#DCE3E0` | `#2F3C38` | Séparateurs décoratifs |
| ControlBorder | `#7F8C87` | `#71807A` | Contour des champs, cases et interrupteurs (≥ 3:1) |
| Text | `#16211E` | `#EAF1EE` | Texte principal |
| TextSecondary | `#52605B` | `#A6B5AF` | Texte d'appoint (≥ 5,6:1) |
| Accent | `#0C6B5E` | `#5FCBB6` | Bouton principal, lien, sélection, focus |
| AccentHover | `#095549` | `#7BD8C6` | Survol du bouton principal |
| OnAccent | `#FFFFFF` | `#07231E` | Texte sur Accent |
| AccentSoft | `#DDEFEA` | `#1C3A34` | Élément de navigation actif, sélection douce |
| RiskNone / Soft | `#1F6F43` / `#E1F2E7` | `#7FD3A0` / `#1B3626` | « Sans risque », état bon |
| RiskLow / Soft | `#2B5F8C` / `#E3EEF7` | `#8DBDE6` / `#1C3042` | « Risque faible », information |
| RiskMedium / Soft | `#8A5200` / `#FBEFD9` | `#F0BC6B` / `#3B2D15` | « À lire avant », avertissement |
| RiskHigh / Soft | `#A8322B` / `#FAE6E3` | `#F39A90` / `#42221F` | « Risque élevé », blocage, panne |

Contrastes vérifiés : tout texte ≥ 4,5:1 sur ses fonds, tout contour de contrôle ≥ 3:1.
Si Windows est en contraste élevé, les brosses reprennent `SystemColors` : traits en `WindowText`, sélection entourée en `Highlight`, contrôles inactifs en `GrayText`.
Clés d'appoint : `Separator`, `SoftBorder`, `SelectionBorder`, `DisabledText`, `DisabledBorder`.

Treemap : 6 teintes sourdes `Brush.Tree1` à `Brush.Tree6`, du même ton que la palette, avec texte ≥ 4,5:1. Les fichiers directs du dossier sont en `Raised`.

## Typographie

`Segoe UI Variable Text, Segoe UI` ; titres en `Segoe UI Variable Display, Segoe UI`. Rien à embarquer. Chiffres tabulaires pour les tailles (`Typography.NumeralAlignment="Tabular"`).

| Style | Taille / graisse | Usage |
|---|---|---|
| `Text.Display` | 34 / SemiBold | Un seul par écran : la réponse (« 38 Go libres ») |
| `Text.Title` | 24 / SemiBold | Titre d'écran |
| `Text.Subtitle` | 17 / SemiBold | Titre de carte |
| `Text.Body` | 14 / Regular | Texte, interligne 21 |
| `Text.BodyStrong` | 14 / SemiBold | Libellé important |
| `Text.Caption` | 12,5 / Regular | Appoint, en TextSecondary |

Longueur de ligne : 680 px maximum pour les paragraphes. Casse de phrase partout, jamais de capitales.

## Espace et formes

- Grille de 4. Marges d'écran 32, entre cartes 16, intérieur de carte 20, entre lignes 8 ou 12.
- Rayons : carte 10, bouton et champ 6, pastille 4 (jamais de gélule), jauge 5.
- Carte : `Surface` + bordure 1 px `Border`. Une carte ne contient jamais une autre carte.
- Contenu limité à 1080 px de large, aligné à gauche. Fenêtre 1180 × 760, minimum 880 × 600.
- Cible cliquable ≥ 36 px de haut ; bouton principal 48.

## Icônes

Tracés originaux dans `Themes/Icons.xaml` : 24 × 24, trait 1,6, extrémités arrondies, `Stroke` = couleur du texte. Aucune police d'icônes (elle diffère entre Windows 10 et 11). Une icône n'est jamais seule : elle accompagne un texte, sinon elle a un nom accessible et une infobulle.
Logo : un disque vu en plan dont un quart est détaché, vert sapin.

## Structure

```
┌───────────────┬──────────────────────────────────────────────┐
│ ◔ PC Optimizer│ Titre de l'écran                [Action]     │
│               │ Phrase d'explication                         │
│ ▌Accueil      │                                              │
│  Diagnostic   │ contenu défilant, 1080 px max                │
│  Espace disque│                                              │
│  Nettoyage    │                                              │
│  Déplacement  │                                              │
│  Démarrage    │                                              │
│  Historique   │                                              │
│               │                                              │
│  Paramètres   │ barre de progression collée en bas si scan   │
└───────────────┴──────────────────────────────────────────────┘
```

Navigation de 220 px, icône et texte, marque verticale de 3 px pour l'écran actif. Sous 1000 px de large, elle se réduit à 104 px : l'icône et, dessous, son nom en 11,5 px. Jamais l'icône seule.
Les messages d'un écran (`Notice`) sont fixes sous l'en-tête : ils restent visibles si la page est défilée.
**Un seul bouton principal par écran**, toujours en haut à droite de l'en-tête, qui change avec l'état (Analyser → Nettoyer la sélection → Terminé).

## Composants

| Composant | Règle |
|---|---|
| `Button.Primary` | Fond Accent, 48 px, un par écran. Le libellé dit ce qui se passe : « Analyser C: », pas « OK » |
| `Button.Secondary` | Contour ControlBorder, 36 px |
| `Button.Quiet` | Texte Accent, sans fond |
| `Button.Danger` | Contour et texte RiskHigh, uniquement dans un récapitulatif irréversible |
| `DiskGauge` | Barre 14 px (28 px en version large) avec contour ControlBorder, segments séparés par 2 px, légende en dessous. Même teinte pour le même usage dans la jauge et la carte. Accent = utilisé, RiskMedium sous 15 % libres, RiskHigh sous 5 % |
| `RiskBadge` | Pastille : icône + texte + couleur. Jamais la couleur seule |
| `FindingCard` | Pastille d'impact, titre, explication, recommandation, « Voir les mesures » replié, bouton vers l'écran utile |
| `Notice` | Bandeau Soft + icône + texte : information, avertissement, blocage |
| `Details` | Expander « Détails techniques », replié par défaut |
| `ProgressPanel` | Étape en clair, barre réelle (indéterminée seulement si la mesure est impossible), élément en cours, bouton toujours actif : « Annuler » pour une lecture, « Arrêter » pour une action, avec ce que l'arrêt laisse derrière lui |
| `RecapDialog` | Voir ci-dessous |
| `EmptyState` | Une phrase qui explique et l'action pour remplir l'écran |

Tous les contrôles ont un état survol, appui, focus clavier (anneau Accent 2 px décalé de 2 px) et désactivé.

### Récapitulatif avant action (`RecapDialog`)

Panneau modal dans la fenêtre, jamais une MessageBox. Dans cet ordre :
1. Titre = l'action. Phrase de description.
2. Lignes du récapitulatif, avec gain estimé.
3. Ligne réversibilité, toujours présente : « Vous pourrez annuler depuis l'Historique », « Se recrée tout seul » ou « Définitif : impossible à annuler ».
4. Avertissements, puis blocages.
5. Case « Créer un point de restauration », si proposée, avec « Il protège Windows, pas vos fichiers personnels. »
6. Boutons : « Annuler » (focus par défaut) et l'action nommée (« Supprimer 3,2 Go »). Irréversible : case « J'ai compris que c'est définitif » obligatoire avant d'activer le bouton.

Après exécution, le même panneau montre le résultat vérifié : ce qui a été fait, l'espace réellement libéré, les éléments ignorés et pourquoi.

## Mouvement

- Changement d'écran : fondu 120 ms. Jauges : remplissage 300 ms, une fois. Survol : 80 ms. Rien d'autre.
- Désactivé si Windows ou les Paramètres demandent moins d'animations (`SystemParameters.ClientAreaAnimation`).

## Écrans

- **Accueil** : phrase d'état (« Votre PC va bien », « 2 points à regarder »), une jauge par disque, puis « À faire en priorité » : 3 actions au plus, chacune avec son gain estimé (« environ 4,1 Go », ou « gain à mesurer »), et un bouton vers l'écran. Bouton principal : « Analyser mon PC ».
- **Diagnostic** : verdict, causes classées, puis matériel, disques, processus, démarrage en sections. Si la cause est matérielle, un bandeau le dit en premier. Exporter en HTML ou JSON.
- **Espace disque** : jauge large, treemap navigable avec fil d'Ariane, onglets Dossiers / Gros fichiers / Fichiers anciens / Doublons. Mention permanente « Lecture seule : rien n'est modifié ».
- **Nettoyage** : une ligne par catégorie (case, nom, explication, risque, taille), jauge avec part récupérable. Hibernation dans une carte à part.
- **Déplacement** : 1. quoi, 2. vers où (disques avec avertissements), 3. récapitulatif. En tête, les déplacements en attente : « Tout est là ? Confirmer » ou « Revenir en arrière ». Jeux Steam et Epic dans une section guidée.
- **Démarrage** : liste avec interrupteur, éditeur, origine. Entrées protégées grisées avec leur raison.
- **Historique** : par jour, résultat, espace libéré, « Annuler » si possible, sinon « Définitif ».
- **Paramètres** : thème, animations, seuils, point de restauration, dossier des journaux, à propos (100 % local, SHA-256 dans la Release).

## Vocabulaire

| On écrit | On n'écrit pas |
|---|---|
| Disque C: | Volume, partition |
| Emplacement | Chemin d'accès |
| Fichiers temporaires | Junk, déchets, erreurs |
| Il faut l'accord administrateur de Windows | Élévation UAC |
| Vérification de la copie | Contrôle SHA-256 (réservé aux détails) |
| Inconnu | N/A, 0, — |
| Disque dur classique (lent) / SSD (rapide) | HDD seul |

Vouvoiement. Les boutons sont à l'infinitif. Une erreur dit ce qui s'est passé, que rien n'a été perdu si c'est vrai, et quoi faire.

## Accessibilité

- Tout est faisable au clavier : ordre de tabulation logique, Échap ferme un récapitulatif, Ctrl+1 à Ctrl+8 pour les écrans.
- `AutomationProperties.Name` sur chaque contrôle sans texte ; progression et résultats annoncés (`LiveSetting`).
- Mise à l'échelle de 100 à 200 % : aucune hauteur fixe sur du texte, retour à la ligne partout, défilement plutôt que coupure.
