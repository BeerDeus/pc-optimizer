# PC Optimizer

App Windows 10/11 x64 en français : diagnostic, analyse de C:, nettoyage, déplacement vers un autre disque.
Public : utilisateur non technique. **Priorité absolue : ne jamais perdre de données.**

## Commandes

```bash
dotnet build PcOptimizer.slnx                                   # compile tout, y compris WPF depuis Linux
dotnet test tests/PcOptimizer.Tests -f net10.0                  # tests Core (Linux, macOS, Windows)
dotnet test tests/PcOptimizer.Tests -f net10.0-windows          # tous les tests (Windows seulement)
dotnet publish src/PcOptimizer.App -c Release -o publish        # .exe unique
```

- Sous Linux : `EnableWindowsTargeting` est actif, WPF compile mais ne s'exécute pas. Ne jamais prétendre avoir testé l'UI : lire les captures de la CI (artifact `captures`).
- La CI (`.github/workflows/ci.yml`, windows-latest) fait foi : build, tests, captures, .exe. Release sur tag `v*` égal à `<Version>`.

## Architecture

| Projet | Rôle | Règle |
|---|---|---|
| `src/PcOptimizer.Core` (net10.0) | Logique, modèles, interfaces | Aucune API Windows. Testable partout |
| `src/PcOptimizer.Windows` | Win32, WMI, registre, processus élevé | Implémente les interfaces de Core. Aucune décision métier |
| `src/PcOptimizer.App` | WPF, MVVM (CommunityToolkit.Mvvm) | Aucun appel système direct : passe par les interfaces |
| `tests/PcOptimizer.Tests` | xUnit | `Core/` portable ; `Windows/` et `App/` seulement en net10.0-windows |

- Un dossier par domaine : `Diagnostics`, `Scanning`, `Cleaning`, `Moving`, `Startup`, `History`, `Safety`, `Actions`, `Elevation`, `Settings`.
- Les contrats entre projets sont dans `*Contracts.cs` / `*Models.cs`.
- Identifiants en anglais ; commentaires, textes d'interface et documentation en français.
- Avertissements = erreurs. Pas de TODO, de stub ni de donnée simulée dans `src/` : les données fictives des captures vivent dans `tests/`.

## Règles de sécurité (non négociables)

1. **Pipeline obligatoire** : simulation → récapitulatif → confirmation → exécution → vérification. Un service d'écriture ne prend en paramètre qu'un `ConfirmedPlan<T>`, qui n'existe qu'après `Simulation<T>.Confirm()`.
2. **Liste noire** : `PathGuard`, codée en dur. Toute écriture ou suppression y passe. Les seules exceptions sont dans `CleanupTargets`, chacune avec son test.
3. **Chemin réel** : contrôle avant et après résolution des liens. Échec de résolution = refus.
4. **Suppression par handle** : ouvrir sans suivre les liens, lire le chemin final du handle, le contrôler, puis supprimer CE handle. Jamais `File.Delete` ni `Directory.Delete(recursive)` sur des données utilisateur ou système.
5. **Jamais d'écrasement** : création avec échec si le nom existe ; en cas de conflit, « nom (2) ».
6. **Déplacement** : journal écrit et vidé sur disque AVANT chaque étape ; l'original n'est supprimé qu'après confirmation, fichier par fichier, si lui et sa copie ont toujours l'empreinte du manifeste.
7. **Processus élevé** : liste fermée de demandes (`ElevatedRequest`), jamais de chemin en paramètre, jamais de dossier utilisateur.
8. **OneDrive** : ne jamais ouvrir un fichier « en ligne uniquement ».
9. **Disque en mauvaise santé** : nettoyage et déplacement bloqués, sauvegarde recommandée.
10. **Rien d'irréversible coché par défaut**, et l'irréversibilité est annoncée avant l'action.
11. **Honnêteté** : donnée indisponible = `null` = « inconnu ». Pas de score, pas de chiffre estimé présenté comme mesuré.
12. **Interdits** : nettoyeur de registre, « RAM booster », désactivation de Defender, de Windows Update ou de services en masse, réseau, télémétrie.
13. **Tests** : uniquement dans des dossiers temporaires créés par le test, jamais sur de vrais dossiers utilisateur, ni sur les vraies clés de démarrage ou les vrais dossiers connus.

## Interface

`docs/DESIGN.md` fait référence (palette, typographie, composants, vocabulaire). Aucune couleur en dur dans les vues.
