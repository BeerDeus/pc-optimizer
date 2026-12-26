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
- Un champ inconnu ou en double, un nom de catégorie approché ou une liste de noms, une valeur absente, une catégorie non système ou un lot de plus de 16 demandes fait refuser **tout** le lot, avant toute action.
- Le travailleur ne touche jamais un dossier utilisateur : sous un autre compte administrateur, « ses » dossiers ne sont pas ceux de la personne devant l'écran.
- Windows.old : le nombre de fichiers personnels annoncé à l'utilisateur accompagne la demande. Le travailleur recompte et refuse s'il en trouve davantage.
- Chaque gestionnaire est enregistré explicitement dans `ElevatedWorker` ou `Program.Main` : pas de découverte automatique.

## Tube nommé

| Risque | Mesure |
|---|---|
| Nom deviné ou réservé à l'avance | 128 bits aléatoires, `FILE_FLAG_FIRST_PIPE_INSTANCE`, une seule instance |
| Connexion d'un autre compte ou du réseau | ACL : utilisateur courant et Administrateurs ; réseau refusé |
| Un autre programme répond à la place du travailleur | Le PID client du tube doit être celui du processus lancé |
| Le travailleur obéit à un autre programme | Le serveur du tube doit être le même fichier `.exe`, dans la même session ; son handle reste ouvert jusqu'à la fin |
| Le serveur, non élevé, emprunte l'identité administrateur | Connexion au niveau « anonyme » |
| Message énorme, tronqué ou malformé | Longueur contrôlée avant allocation (64 Ko vers le travailleur, 1 Mo vers l'application), JSON strict, fin de session à la première anomalie |
| Travailleur ou application qui disparaît | Signe de vie toutes les 5 s, délais des deux côtés ; tube fermé = arrêt du travail et remise en marche des services arrêtés |

Le nom du tube est visible dans la ligne de commande : il n'est pas un secret. Ce sont les contrôles de PID et de programme qui comptent.

## Chargement de code étranger (« DLL planting »)

L'application est un `.exe` unique. Au démarrage, .NET extrait les DLL natives de WPF (`*_cor3.dll`) dans `%TEMP%\.net\PCOptimizer\…`. Ce dossier, comme souvent celui du `.exe`, est **modifiable sans droits, donc par un programme malveillant de la session**.

Le danger vient de l'ordre de recherche de .NET. Pour chaque DLL demandée, même `kernel32`, il essaie par **chemin complet** le dossier du `.exe`, puis le dossier d'extraction, puis seulement `System32`. Ni `SetDefaultDllDirectories` ni l'attribut `DefaultDllImportSearchPaths` n'y changent rien : ils ne règlent que la recherche faite par Windows à partir d'un simple nom.

| Moment | Mesure |
|---|---|
| Juste avant la fenêtre UAC (`LaunchSafety`) | Refus si le dossier d'extraction contient autre chose que des `*_cor3.dll`, si le dossier du `.exe` contient un fichier portant le nom d'une DLL de System32 un `PCOptimizer.exe.local` (fichier ou dossier) ou un réglage `PCOptimizer.*.json` (le `.exe` lit `PCOptimizer.runtimeconfig.dev.json`, qui peut lui faire charger une DLL), ou si une variable `DOTNET_*`, `CORECLR_*`, `COMPlus_*` ou `COR_*` est définie pour l'utilisateur. Refus aussi si ce contrôle est impossible |
| Début du travailleur (`NativeLibraryHardening`) | Toute DLL de Windows demandée par une assembly .NET est chargée depuis System32 par chemin complet ; les plus courantes sont préchargées ; `SetDefaultDllDirectories(System32)` pour le reste |
| Pendant tout le travailleur | WPF n'est jamais initialisé : `Program.Main` aiguille avant toute référence à WPF. Aucune DLL extraite n'est nécessaire |
| À la compilation | `StartupHookSupport=false`, `EventSourceSupport=false` |

### Outils de Windows

- `dism.exe` et `powercfg.exe` sont lancés par chemin complet, lu par l'API Windows et non dans `%SystemRoot%`, qu'un utilisateur peut redéfinir. Leurs arguments sont codés en dur.
- Leur environnement est assaini : variables de profilage et de .NET retirées, `PATH` réduit à Windows.
- DISM extrait et exécute des fichiers dans `TEMP`, et tout utilisateur peut ajouter des fichiers dans `C:\Windows\Temp`. Chaque lancement reçoit donc son propre dossier (`TEMP`, `TMP`, `/ScratchDir`) : nom aléatoire, accès réservé à SYSTEM et aux Administrateurs, sans héritage, posé par la création elle-même. Il est ensuite supprimé par handle.

### Limites restantes

- **Entre le contrôle et l'élévation**, la fenêtre UAC peut rester ouverte longtemps. Une DLL posée à ce moment-là, à côté du `.exe` ou dans le dossier d'extraction, peut être chargée par Windows ou par .NET avant notre première instruction.
- **`System.Private.CoreLib`** n'accepte pas d'interception : les DLL qu'il demande plus tard passent par la recherche habituelle de .NET. Précharger la bonne DLL ne l'empêche pas d'en charger une autre par chemin complet.
- **Le contenu des `*_cor3.dll`** n'est pas vérifié. Le travailleur ne les charge pas.
- **Variables lues avant notre code** : `DOTNET_GCPath` et `DOTNET_GCName` font charger un ramasse-miettes étranger, `DOTNET_DiagnosticPorts` ouvre le processus à un outil de diagnostic, `CORECLR_PROFILER` charge un profileur. Le contrôle ne voit que les variables de l'utilisateur courant : si un **autre** compte administrateur valide la fenêtre UAC, ce sont les siennes qui s'appliquent.
- Un programme malveillant déjà actif dans la session peut aussi lancer lui-même `PCOptimizer.exe` en administrateur, sans passer par nos contrôles : voir la limite de l'UAC plus haut.

Pour réduire le risque : garder `PCOptimizer.exe` seul dans un dossier, plutôt que dans Téléchargements.

### Application lancée en administrateur

Ce n'est pas nécessaire et cela étend tous ces risques à l'interface entière, WPF compris. `IElevatedClient.IsElevated` permet à l'interface d'afficher l'avertissement `LaunchSafety.RunningElevatedWarning`.

### Fichiers lus par le travailleur

Pour retrouver une entrée de démarrage commune à la machine, le travailleur relit l'inventaire, et donc les informations de version (éditeur, nom) des programmes concernés. Ces fichiers peuvent être modifiables par l'utilisateur. Ils sont lus comme des données par `version.dll`, jamais exécutés ; un fichier piégé viserait une faille de ce lecteur de Windows.

## Attaques par liens

`C:\Windows\Temp` est modifiable par tous. Un lien placé là pourrait faire supprimer un autre dossier par un processus administrateur.

1. Un lien n'est jamais parcouru. Un élément dont Windows ne donne pas la nature n'est ni parcouru ni supprimé.
2. Un dossier est listé par un handle ouvert sans suivre les liens, dont le chemin réel est contrôlé, même pour une simple mesure.
3. Chaque élément est ouvert sans suivre les liens. Le chemin final **du handle** doit être exactement celui attendu et passer `PathGuard`.
4. L'âge et la nature (fichier, dossier, lien) sont relus sur ce handle.
5. La suppression porte sur ce même handle : remplacer un dossier parent par une junction entre le contrôle et l'action n'a aucun effet.
6. Les liens sont laissés en place. Dans Windows.old seulement, le lien lui-même est retiré, jamais sa cible.

Les fichiers sont ouverts en exclusivité : un fichier utilisé est ignoré et compté.

## Droits étendus

Pour Windows.old, le travailleur active sur son propre jeton `SeBackupPrivilege` pour mesurer, et en plus `SeRestorePrivilege` pour supprimer, le temps du traitement, puis rétablit l'état précédent. Ces droits ignorent les autorisations NTFS, pas `PathGuard`. `SeTakeOwnershipPrivilege` n'est pas utilisé.

## Services

`wuauserv` et `bits` ne sont arrêtés que s'ils tournent, puis relancés même après une erreur ou une annulation. Un état de Windows Update illisible interdit le nettoyage. Leur type de démarrage n'est jamais modifié. Si le travailleur est tué entre les deux, ils restent arrêtés jusqu'à ce que Windows les relance à la demande ou au redémarrage suivant.

## Données

Aucun accès réseau, aucune télémétrie. Mots de passe, cookies, favoris et historique des navigateurs sont exclus deux fois : ils ne font partie d'aucune cible, et leurs noms sont refusés à tout niveau d'un cache.
