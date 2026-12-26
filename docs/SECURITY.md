# Sécurité

Ce document décrit ce dont PC Optimizer se protège, comment, et ce qu'il ne peut pas empêcher.

## Deux processus

| Processus | Droits | Rôle |
|---|---|---|
| Application | Ceux de l'utilisateur | Interface, analyses, nettoyage des dossiers personnels, déplacement |
| Travailleur (`PCOptimizer.exe --worker-elevated <tube>`) | Administrateur | Un lot d'opérations système, puis il se termine |

L'application ne demande jamais de droits au lancement. Le travailleur n'existe que le temps d'un lot, après une fenêtre UAC.

## Ce que l'UAC garantit, et ne garantit pas

Microsoft ne considère pas l'UAC comme une frontière de sécurité entre les programmes **d'un même utilisateur** membre des administrateurs. Un logiciel malveillant déjà actif dans la session peut remplacer un `.exe` placé dans un dossier modifiable, injecter du code dans l'application ou montrer sa propre fenêtre UAC. PC Optimizer ne peut pas l'empêcher.

L'objectif est donc plus modeste : **ne pas offrir de raccourci**. Détourner le canal ou les fichiers de PC Optimizer ne doit rien apporter de plus que la liste fermée d'opérations ci-dessous.

## Liste fermée d'opérations

`ElevatedRequest` est la seule entrée du travailleur : point de restauration, mesure et nettoyage de quatre catégories système, hibernation, entrée de démarrage commune à la machine, lecture des compteurs des disques.

- Aucune demande ne contient de chemin, de nom de service, de commande ou d'argument. Le travailleur recalcule toutes les cibles et repasse par `PathGuard`.
- Un champ inconnu ou en double, une valeur absente, une catégorie non système ou un lot de plus de 16 demandes fait refuser **tout** le lot, avant toute action.
- Le travailleur ne touche jamais un dossier utilisateur : sous un autre compte administrateur, « ses » dossiers ne sont pas ceux de la personne devant l'écran.
- Windows.old : le nombre de fichiers personnels annoncé à l'utilisateur accompagne la demande. Le travailleur recompte et refuse s'il en trouve davantage.
- Chaque gestionnaire est enregistré explicitement dans `ElevatedWorker` ou `Program.Main` : pas de découverte automatique.

## Tube nommé

| Risque | Mesure |
|---|---|
| Nom deviné ou réservé à l'avance | 128 bits aléatoires, `FILE_FLAG_FIRST_PIPE_INSTANCE`, une seule instance |
| Connexion d'un autre compte ou du réseau | ACL : utilisateur courant et Administrateurs ; réseau refusé |
| Un autre programme répond à la place du travailleur | Le PID client du tube doit être celui du processus lancé |
| Le travailleur obéit à un autre programme | Le serveur du tube doit être le même fichier `.exe`, dans la même session |
| Le serveur, non élevé, emprunte l'identité administrateur | Connexion au niveau « anonyme » |
| Message énorme, tronqué ou malformé | Longueur contrôlée avant allocation (64 Ko vers le travailleur, 1 Mo vers l'application), JSON strict, fin de session à la première anomalie |
| Travailleur ou application qui disparaît | Signe de vie toutes les 5 s, délais des deux côtés ; tube fermé = arrêt du travail et remise en marche des services arrêtés |

Le nom du tube est visible dans la ligne de commande : il n'est pas un secret. Ce sont les contrôles de PID et de programme qui comptent.

## Chargement de code étranger (« DLL planting »)

L'application est un `.exe` unique. Au démarrage, .NET extrait ses DLL natives (surtout celles de WPF) dans `%TEMP%\.net\PCOptimizer\…`, **un dossier que l'utilisateur, donc un programme malveillant de sa session, peut modifier**. Un processus administrateur qui les chargerait exécuterait ce code avec ses droits.

- Le travailleur est appelé **avant toute référence à WPF** : `Program.Main` le détecte en premier, et le code WPF vit dans une autre méthode. Il n'a besoin d'aucune DLL extraite.
- Il appelle aussitôt `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)` : une DLL demandée sans chemin complet n'est cherchée que dans `System32`. Les appels de `PcOptimizer.Windows` sont en plus limités à `System32` par attribut.
- `dism.exe` et `powercfg.exe` sont lancés par chemin absolu, lu par l'API Windows et non dans `%SystemRoot%`, qu'un utilisateur peut redéfinir. Leurs arguments sont codés en dur.
- Leur environnement est assaini : variables de profilage et de .NET retirées, `PATH` réduit à Windows, `TEMP` pointant vers `C:\Windows\Temp`, car DISM y extrait et exécute des fichiers.

**Limite connue** : des variables d'environnement posées par l'utilisateur (`DOTNET_STARTUP_HOOKS`, `CORECLR_PROFILER`…) sont lues par .NET avant la première ligne de notre code. Le premier cas se ferme par la propriété `StartupHookSupport=false` du projet ; le second relève de la limite de l'UAC décrite plus haut.

## Attaques par liens

`C:\Windows\Temp` est modifiable par tous. Un lien placé là pourrait faire supprimer un autre dossier par un processus administrateur.

1. Un lien n'est jamais parcouru. Un point d'analyse de nature inconnue est traité comme un lien.
2. Chaque élément est ouvert sans suivre les liens. Le chemin final **du handle** doit être exactement celui attendu et passer `PathGuard`.
3. L'âge et la nature (fichier, dossier, lien) sont relus sur ce handle.
4. La suppression porte sur ce même handle : remplacer un dossier parent par une junction entre le contrôle et l'action n'a aucun effet.
5. Les liens sont laissés en place. Dans Windows.old seulement, le lien lui-même est retiré, jamais sa cible.

Les fichiers sont ouverts en exclusivité : un fichier utilisé est ignoré et compté.

## Droits étendus

Pour Windows.old, le travailleur active `SeBackupPrivilege` et `SeRestorePrivilege` sur son propre jeton, le temps du traitement, puis rétablit l'état précédent. Ces droits ignorent les autorisations NTFS, pas `PathGuard`. `SeTakeOwnershipPrivilege` n'est pas utilisé.

## Services

`wuauserv` et `bits` ne sont arrêtés que s'ils tournent, puis relancés même après une erreur ou une annulation. Leur type de démarrage n'est jamais modifié. Si le travailleur est tué entre les deux, ils restent arrêtés jusqu'à ce que Windows les relance à la demande ou au redémarrage suivant.

## Données

Aucun accès réseau, aucune télémétrie. Mots de passe, cookies, favoris et historique des navigateurs sont exclus deux fois : ils ne font partie d'aucune cible, et leurs noms sont refusés à tout niveau d'un cache.
