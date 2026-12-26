# Déplacer des fichiers sans jamais perdre un octet

Ce document décrit ce que fait vraiment le code de `src/PcOptimizer.Core/Moving` (moteur) et `src/PcOptimizer.Windows/Moving` (Windows).

## Invariant

> À tout instant, y compris après une coupure de courant à n'importe quelle instruction, chaque fichier original existe intact à au moins un endroit connu du journal.

Trois règles le garantissent :

1. **Suppression par paire** (`PairedDeletion`) : un fichier n'est supprimé que si son jumeau, à l'autre emplacement, vient d'être relu sur le disque et contient les mêmes octets. Les deux fichiers restent ouverts pendant toute l'opération.
2. **Jamais d'écrasement** : chaque création et chaque renommage échoue si le nom existe. On prend alors « nom (2) ».
3. **Inconnu = intouchable** : un fichier absent du manifeste n'est jamais supprimé. Un dossier n'est supprimé que s'il est vide, et c'est Windows qui le garantit.

La règle 1 vaut aussi pour une copie validée encore dans le dossier temporaire : annuler relit l'original **et** la copie avant de la retirer.

Seule autre suppression, `MoveEngine.DiscardFragment`, limitée au dossier temporaire du déplacement :
- un fragment **jamais validé**, si son original a toujours la taille et la date du début ;
- une copie **à refaire**, si l'original, relu à l'instant, contient toujours tout ce qui avait été copié.

Dans tous les autres cas, l'exemplaire est gardé et signalé. S'il gêne une nouvelle copie, il est renommé « nom (copie précédente) ».

## Emplacements

| Nom | Exemple | Rôle |
|---|---|---|
| Source | `C:\Données\Projets` | Original |
| Copie temporaire | `D:\Perso\Projets.pcopt-<id>.partiel\contenu` | Copie en cours, avec un fichier marqueur à côté |
| Destination | `D:\Perso\Projets` ou `Projets (2)` | Copie vérifiée |
| Original mis de côté | `C:\Données\Projets.pcopt-original-<id>` | Original, quand un lien prend sa place |
| Journal | `%LOCALAPPDATA%\PCOptimizer\journal\<id>.jsonl` | Tout ce qui permet de reprendre |

## États

```
Planned → Copying → Verified → Promoted → AwaitingConfirmation → DeletingOriginals → Completed
    └────────┴─────────┴──────────┴──────────────┴──→ RollingBack → RolledBack

Aucune issue possible (disque perdu) : → Closing → Closed
```

| État | Où sont les originaux | Reprendre | Revenir |
|---|---|---|---|
| Planned, Copying, Verified | Source | Oui | Oui |
| Promoted | Source ou mis de côté | Oui | Oui |
| AwaitingConfirmation | Source ou mis de côté, aussi longtemps que voulu | Seulement si la bascule a été perdue | Oui |
| DeletingOriginals | Chacun a une copie vérifiée | Oui | **Non** |
| RollingBack | Source | Oui | Oui (c'est la même action) |
| Closing | Source, sauf ceux déjà supprimés | Oui | Non |

**Pourquoi pas de retour pendant `DeletingOriginals`** : il faudrait recopier vers la source les originaux déjà supprimés, sur un disque souvent presque plein, avec tous les risques d'une nouvelle copie. Or chaque original supprimé a déjà un jumeau relu à la destination : continuer est toujours plus sûr. Pour ramener les fichiers, on fait un nouveau déplacement dans l'autre sens. Le récapitulatif le dit avant de commencer.

## Séquence

Chaque effet est précédé d'une **intention** écrite et vidée sur le disque, puis suivi d'un **fait**. Si le journal ne peut pas être écrit, l'effet n'a pas lieu.

1. **Plan** : la première ligne du journal contient le manifeste complet.
2. **Dossier temporaire** : création stricte, puis marqueur portant l'identifiant du déplacement.
3. **Copie**, fichier par fichier :
   - l'original est ouvert en interdisant toute modification, **avant** de toucher à un exemplaire déjà présent ;
   - copie du contenu, des flux alternatifs, des dates, des attributs et des droits explicites, puis écriture physique ;
   - empreinte SHA-256 de l'original, puis **relecture de la copie sur le disque**, sans passer par la mémoire de Windows. Si le pilote refuse la lecture directe, le compte rendu le dit ;
   - si les empreintes diffèrent, ou si l'original a changé entre-temps, la copie est refaite (3 essais), sinon arrêt propre.
4. **Complément** : la source est relue en entier. Un fichier nouveau ou modifié est copié (3 tours). Un fichier supprimé par l'utilisateur reste dans la copie et est signalé.
5. **Nom final** : un seul renommage atomique, sans écrasement, puis scellé (voir plus bas).
6. **Bascule**, après une dernière comparaison de la source :
   - dossier Windows : l'ancien emplacement est journalisé, le nouveau est enregistré, puis relu ;
   - avec lien : l'original est mis de côté, puis une junction prend sa place. Si elle échoue, l'original reprend sa place aussitôt ;
   - sinon : rien, l'original reste où il est.
7. **Attente** : les deux exemplaires existent. L'utilisateur vérifie.
8. **Confirmation** : suppression par paire de chaque original, avec un contrôle de plus : il doit toujours avoir l'empreinte du manifeste.

Le **retour** applique la même suppression par paire dans l'autre sens. Il remet d'abord l'ancien emplacement en service, puis retire les copies. Une copie modifiée ou créée depuis est gardée et listée.
- Le récapitulatif compte le **travail récent** qui sortira du dossier en service, et dit où il restera.
- Si plus d'un original sur vingt manque, la copie reste en service et le retour est refusé.
- La vérification finale contrôle la présence, la taille et la date de chaque original.

Une **annulation pendant la copie** enchaîne tout de suite sur le retour. Tout ce qui était validé est relu des deux côtés : sur un gros déplacement presque fini, cela prend du temps. On peut fermer l'application et reprendre plus tard. Une fois la copie nommée, la bascule va à son terme : elle est brève et réversible.

Un déplacement **sans issue** peut être retiré de la liste. Ce n'est proposé (`MoveJob.CanClose`) que si ni la suite ni le retour ne peuvent aboutir :
- **Disque perdu ou en panne** : aucun fichier n'est supprimé. Si la destination est perdue, ce qui reste des originaux est remis en service à l'ancien emplacement : dossier Windows rétabli, lien retiré, original renommé. Le compte rendu dit combien de fichiers ne sont plus que sur le disque de destination.
- **Journal abîmé** : le journal est rangé tel quel dans `journal\archives`, sans rien écraser. Aucun autre fichier n'est touché.

La situation est revérifiée au moment d'agir : si le disque est revenu, la clôture est refusée et la reprise proposée.

Un **échec** (disque plein, fichier ouvert, disque débranché) s'arrête sans rien défaire : l'utilisateur choisit entre Reprendre et Annuler.

## Pourquoi une coupure ne perd rien

| Coupure pendant | Ce qui existe | Au redémarrage |
|---|---|---|
| L'écriture du journal | Tout, l'effet n'a pas commencé | Dernière ligne incomplète retirée |
| Une copie | L'original, un fragment dans le dossier temporaire | Fragment retiré, copie refaite |
| Le renommage final | L'original, la copie sous l'un des deux noms | Si `contenu` existe, le renommage n'a pas eu lieu |
| Le changement d'emplacement Windows | L'original et la copie | L'emplacement actuel est relu |
| La pose du lien | L'original mis de côté et la copie | Dossier vide ou absent : lien refait |
| La suppression d'un original | La copie, relue à l'instant | Original absent = déjà fait |
| Le retrait d'une copie | L'original, relu à l'instant | Copie absente = déjà fait |

À la reprise, le journal dit ce qui était **prévu** et le disque dit ce qui est **fait**. Une copie « faite » est relue avant d'être crue. La relecture a lieu aussi quand la copie porte déjà son nom final : un écart avant la bascule est un échec, après la bascule c'est le travail de l'utilisateur, et il est signalé.

**Un disque débranché n'est pas un constat.** Sans disque, tout fichier est « introuvable ». Aucun résultat n'est donc journalisé sur un fichier, et aucun déplacement n'est clos, sans vérifier que les deux disques, reconnus à leur numéro de série, sont là.

### Ce que Windows n'a pas encore écrit

Au retour d'un renommage ou d'une suppression, l'effet peut n'être que dans le cache. NTFS l'écrit plus tard, dans l'ordre pour un même volume, mais **sans aucun ordre entre deux volumes** : le journal sur C: peut survivre à un renommage plus ancien sur D:.

- **Sceller** : juste après le nom final, après la pose du lien et avant de clore, un petit fichier est créé sur le volume concerné, vidé sur le disque, puis retiré. Tout ce qui le précède sur ce volume est alors physiquement écrit.
- **Réparer** : si malgré tout le nom final, le lien ou l'emplacement Windows a été perdu, `ListOpenJobsAsync` le voit et propose Reprendre. La confirmation est bloquée en attendant.
- **Retraiter** : un fichier noté supprimé mais revenu repasse par la suppression par paire.
- Le registre est vidé sur le disque dès que l'emplacement Windows change.

La question « la copie avait-elle déjà son nom final ? » est tranchée une seule fois, au début du retour, et journalisée. Sinon, un fichier étranger portant ce nom pourrait être pris pour notre copie.

## Journal

- Une ligne = JSON, tabulation, SHA-256. La somme couvre la ligne **et la somme précédente** : modifier, retirer ou déplacer une ligne se voit.
- Dernière ligne illisible : ignorée. Toute autre ligne illisible : le déplacement est figé, signalé (`MoveJob.Problem`), et plus rien n'est touché.
- Un fichier de verrou par déplacement empêche deux instances d'y travailler. Un verrou commun empêche d'en ouvrir deux sur le même emplacement.
- Au départ, de l'espace est réservé à côté du journal (256 Ko, plus 768 octets par fichier). Si C: se remplit, cette réserve est rendue pour que la confirmation, qui libère C:, reste possible.
- L'intention de copie ou de suppression couvre un lot (64 fichiers ou 256 Mo). Le « fait » reste individuel.

## Refus à la simulation

Source ou cible en liste noire, OneDrive, fichiers en ligne, chiffrés ou spéciaux, destination chiffrée, dossiers Windows imbriqués, jeux Steam ou Epic, réseau, format autre que NTFS ou ReFS, disque en panne, place insuffisante (1 Go ou 5 % de marge), fichier ouvert ou refusé, nom non pris en charge, déplacement déjà ouvert au même endroit.

**Disque amovible** : interdit pour un dossier Windows, car une session sans Bureau ni Documents est dégradée et les programmes enregistrent ailleurs sans prévenir. Autorisé avec un avertissement fort pour un élément choisi.

**Autres services de synchronisation** (Dropbox, Google Drive…) : avertissement s'ils sont reconnus à un nom de dossier ou à leurs fichiers. Ce n'est qu'un indice, donc la confirmation rappelle toujours que supprimer les originaux peut les retirer du nuage.

**Liens dans la source** : laissés en place et signalés. L'option « laisser un lien » est alors refusée.

## Limites connues

- Le propriétaire et les règles d'audit d'un fichier ne sont pas reportés : il faudrait des droits administrateur. Les droits hérités viennent du nouveau dossier parent.
- Les fichiers creux ou compressés occupent leur taille complète à l'arrivée. Les liens physiques deviennent des fichiers séparés.
- Un dossier qui porte lui-même un flux alternatif n'est pas supprimé : ce flux n'est pas copié.
- Si le disque de destination est perdu pendant `DeletingOriginals`, les originaux restants n'ont pas été touchés et la clôture les remet en service, mais ceux déjà supprimés n'existent plus que sur ce disque.
- L'invariant suppose un disque qui respecte les demandes d'écriture physique. La relecture avant chaque suppression limite ce risque sans l'annuler.

## Tests

- `Core/Moving/MoveCrashTests` : coupure avant, pendant et après **chaque** écriture d'un déplacement complet et d'un retour, puis reprise ou retour, puis seconde coupure à chaque écriture de la récupération (toutes sous Linux ; sous Windows, un échantillon qui couvre chaque type d'étape, voir `FaultSampling`). Un vérificateur indépendant du moteur contrôle l'invariant.
- `Core/Moving/MovePowerLossTests` : vraie coupure de courant. Un disque fictif perd ce qui n'a pas été vidé, C: et D: séparément, à chaque écriture d'un déplacement et d'un retour.
- `Core/Moving/MoveReviewTests` : défauts trouvés par une relecture indépendante, chacun d'abord reproduit.
- `Core/Moving/MoveFaultTests` : disque plein, verrou, corruption, annulation, débranchement à chaque écriture, changements faits par l'utilisateur.
- `Core/Moving/MoveCloseTests` : clôture, coupée à chaque écriture, et archivage d'un journal abîmé.
- `Windows/Moving` : vrai système de fichiers dans un dossier temporaire, coupures comprises. L'emplacement des vrais dossiers Windows n'est jamais changé.
