# Relectures : points à corriger

État au 26 décembre 2026. Rien ici n'est corrigé sauf mention contraire.
Travail entamé non compilable : `nettoyage-en-cours.patch` (à appliquer sur le commit `4baf5bb`).
Tests jetables du relecteur, à convertir en vrais tests : `RelecturePerteJetable.cs.txt`.

## Perte de données (nettoyage)
1. **BLOQUANT** Temp : un vieux fichier dans un dossier récent est supprimé (installateur NSIS qui remet d'anciennes dates). Ne pas descendre dans un dossier créé il y a moins de 7 jours ; exiger aussi un ChangeTime NTFS ancien lu sur le handle ; épargner ce qui est postérieur au dernier démarrage. `CleanupEngine.cs:217, 479`
2. Windows.old : courriers (.pst, .ost, Thunderbird), profils Firefox et pense-bêtes d'AppData non annoncés. `WindowsOldCleaner.cs:67-124`
3. Corbeille : comparer éléments et octets PAR disque, refuser au moindre écart, relire juste avant. `CleanupService.cs:473`
4. Corbeille : nommer chaque disque dans le récapitulatif, exclure les disques USB.
5. **Bloquant pour le déplacement** `PathGuard.cs:58` : protéger aussi l'emplacement réel de C:\Users et du profil s'ils sont déportés par junction.
6. Démarrage : avertir pour les outils de synchronisation et de sauvegarde (OneDrive, Dropbox, Acronis…).
7. `WindowsUpdateActivity.cs:34` : lecture null doit valoir Unknown, donc interdiction.
8. Windows.old : reparse point illisible = comptage inconnu, pas « lien ».
9. Vérification qui affirme à tort après DISM ou une annulation partielle. `CleanupService.cs:576`
10. Hibernation : avertir aussi sur PC fixe (veille hybride) et sur l'action batterie critique.
11. Exclure %TEMP%\.net (DLL extraites des programmes .NET, dont nous).
12. Appliquer PlaceholderScope dans WindowsCleanupFileSystem et PinnedEntry.
13. Ne pas interroger l'API Windows Update après l'arrêt du service.

## Sécurité
1. **IMPORTANT** Le processus administrateur peut charger une DLL piégée depuis le dossier du .exe ou %TEMP%\.net : contrôle des dossiers avant runas, préchargement depuis System32 en première instruction de Main, EventSourceSupport=false, corriger SECURITY.md:46-49 et le commentaire d'AssemblyAttributes.cs.
2. **IMPORTANT** DISM utilise C:\Windows\Temp : créer un dossier aléatoire à ACL protégée (TEMP, TMP, /ScratchDir). `WindowsSystemCommands.cs:84`
3. ✅ Corrigé (tests des trois cas à ajouter). Un SID ou GUID collé à une lettre passe dans le rapport : `S-1-\d+(?:-\d+)+` sans `\b`. `PersonalDataScrubber.cs:131`
4. Mineurs : lister par handle épinglé ; SeRestore inutile en mesure ; refuser les virgules dans les enums JSON ; documenter DOTNET_GCPath et DOTNET_DiagnosticPorts ; avertir si l'app est lancée en administrateur ; garder un seul handle dans ProgramIdentity ; Release : séparer construction (lecture) et publication (écriture), actions épinglées par SHA, attestation de provenance.

## Relectures non faites
- Perte de données du **moteur de déplacement** : interrompue avant son rapport. À relancer, c'est la plus importante.
- Interface : à faire à partir des captures de la CI.

## CI Windows du commit 923b67d : 1369 tests verts, 15 rouges, puis arrêt
Rouges : OperationHostTests.Affiche_un_avancement_reel (App) et 14 tests Core/Moving (coupures puis reprise ou retour, source modifiée pendant la copie), verts sous Linux. Extraits :
```
[xUnit.net 00:00:23.40]     PcOptimizer.Tests.App.OperationHostTests.Affiche_un_avancement_reel_ou_dit_qu_il_est_inconnu [FAIL]
[xUnit.net 00:00:23.40]       Assert.True() Failure
[xUnit.net 00:00:23.40]       Expected: True
[xUnit.net 00:00:23.40]       Actual:   False
[xUnit.net 00:00:23.40]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\App\OperationHostTests.cs(37,0): at PcOptimizer.Tests.App.OperationHostTests.Affiche_un_avancement_reel_ou_dit_qu_il_est_inconnu()
[xUnit.net 00:02:32.26]     PcOptimizer.Tests.Core.Moving.MoveCrashTests.Coupure_a_chaque_ecriture_puis_reprise(scenario: "fichier") [FAIL]
[xUnit.net 00:02:32.26]       System.InvalidOperationException : Coupure After à l'écriture 1 : The process cannot access the file '7b8df18485ed4784a876015798073950.jsonl' because it is being used by another process.
[xUnit.net 00:02:32.26]       ---- System.IO.IOException : The process cannot access the file '7b8df18485ed4784a876015798073950.jsonl' because it is being used by another process.
[xUnit.net 00:02:32.26]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveCrashTests.cs(144,0): at PcOptimizer.Tests.Core.Moving.MoveCrashTests.<>c__DisplayClass10_0.<<ForEachCrashAsync>b__2>d.MoveNext
[xUnit.net 00:03:31.63]     PcOptimizer.Tests.Core.Moving.MoveCrashTests.Coupure_a_chaque_ecriture_puis_reprise(scenario: "dossier") [FAIL]
[xUnit.net 00:03:31.63]       System.InvalidOperationException : Coupure After à l'écriture 1 : The process cannot access the file '4703a88865514347a7779b99b141dffc.jsonl' because it is being used by another process.
[xUnit.net 00:03:31.63]       ---- System.IO.IOException : The process cannot access the file '4703a88865514347a7779b99b141dffc.jsonl' because it is being used by another process.
[xUnit.net 00:03:31.63]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveCrashTests.cs(144,0): at PcOptimizer.Tests.Core.Moving.MoveCrashTests.<>c__DisplayClass10_0.<<ForEachCrashAsync>b__2>d.MoveNext
[xUnit.net 00:04:37.01]     PcOptimizer.Tests.Core.Moving.MoveCrashTests.Coupure_a_chaque_ecriture_puis_retour(scenario: "fichier") [FAIL]
[xUnit.net 00:04:37.01]       System.InvalidOperationException : Coupure After à l'écriture 1 : The process cannot access the file 'faa04d29e7a340829867b2d6e3e8fe64.jsonl' because it is being used by another process.
[xUnit.net 00:04:37.01]       ---- System.IO.IOException : The process cannot access the file 'faa04d29e7a340829867b2d6e3e8fe64.jsonl' because it is being used by another process.
[xUnit.net 00:04:37.01]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveCrashTests.cs(144,0): at PcOptimizer.Tests.Core.Moving.MoveCrashTests.<>c__DisplayClass10_0.<<ForEachCrashAsync>b__2>d.MoveNext
[xUnit.net 00:04:37.71]     PcOptimizer.Tests.Core.Moving.MoveCrashTests.Coupure_a_chaque_ecriture_puis_retour(scenario: "dossier avec lien") [FAIL]
[xUnit.net 00:04:37.71]       System.InvalidOperationException : Coupure After à l'écriture 1 : The process cannot access the file '2c88ea0e385c4b99b228ef62278a3a9f.jsonl' because it is being used by another process.
[xUnit.net 00:04:37.71]       ---- System.IO.IOException : The process cannot access the file '2c88ea0e385c4b99b228ef62278a3a9f.jsonl' because it is being used by another process.
[xUnit.net 00:04:37.71]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveCrashTests.cs(144,0): at PcOptimizer.Tests.Core.Moving.MoveCrashTests.<>c__DisplayClass10_0.<<ForEachCrashAsync>b__2>d.MoveNext
[xUnit.net 00:04:38.25]     PcOptimizer.Tests.Core.Moving.MoveCrashTests.Coupure_a_chaque_ecriture_puis_retour(scenario: "dossier") [FAIL]
[xUnit.net 00:04:38.25]       System.InvalidOperationException : Coupure After à l'écriture 1 : The process cannot access the file '7a46d612fb364c4e8247fba6f11f4de1.jsonl' because it is being used by another process.
[xUnit.net 00:04:38.25]       ---- System.IO.IOException : The process cannot access the file '7a46d612fb364c4e8247fba6f11f4de1.jsonl' because it is being used by another process.
[xUnit.net 00:04:38.25]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveCrashTests.cs(144,0): at PcOptimizer.Tests.Core.Moving.MoveCrashTests.<>c__DisplayClass10_0.<<ForEachCrashAsync>b__2>d.MoveNext
[xUnit.net 00:04:39.00]     PcOptimizer.Tests.Core.Moving.MoveCrashTests.Coupure_a_chaque_ecriture_puis_retour(scenario: "dossier connu") [FAIL]
[xUnit.net 00:04:39.00]       System.InvalidOperationException : Coupure After à l'écriture 1 : The process cannot access the file '4dcbd2e335364dd78e0b90b6fd2626ba.jsonl' because it is being used by another process.
[xUnit.net 00:04:39.00]       ---- System.IO.IOException : The process cannot access the file '4dcbd2e335364dd78e0b90b6fd2626ba.jsonl' because it is being used by another process.
[xUnit.net 00:04:39.00]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveCrashTests.cs(144,0): at PcOptimizer.Tests.Core.Moving.MoveCrashTests.<>c__DisplayClass10_0.<<ForEachCrashAsync>b__2>d.MoveNext
[xUnit.net 00:06:31.54]     PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(scenario: "dossier avec lien") [FAIL]
[xUnit.net 00:06:31.54]       Assert.Contains() Failure: Sub-string not found
[xUnit.net 00:06:31.54]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveFaultTests.cs(335,0): at PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(String scena
[xUnit.net 00:06:31.60]     PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(scenario: "dossier connu") [FAIL]
[xUnit.net 00:06:31.60]       Assert.Contains() Failure: Sub-string not found
[xUnit.net 00:06:31.60]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveFaultTests.cs(335,0): at PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(String scena
[xUnit.net 00:06:31.65]     PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(scenario: "dossier") [FAIL]
[xUnit.net 00:06:31.65]       Assert.Contains() Failure: Sub-string not found
[xUnit.net 00:06:31.65]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveFaultTests.cs(335,0): at PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(String scena
[xUnit.net 00:06:31.69]     PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(scenario: "fichier") [FAIL]
[xUnit.net 00:06:31.69]       Assert.Contains() Failure: Sub-string not found
[xUnit.net 00:06:31.69]         D:\a\pc-optimizer\pc-optimizer\tests\PcOptimizer.Tests\Core\Moving\MoveFaultTests.cs(335,0): at PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_sans_arret_echoue_proprement(String scena
[xUnit.net 00:06:32.67]     PcOptimizer.Tests.Core.Moving.MoveFaultTests.Source_modifiee_une_fois_pendant_la_copie(scenario: "dossier") [FAIL]
[xUnit.net 00:06:32.67]       Assert.Equal() Failure: Values differ
[xUnit.net 00:06:32.67]       Expected: Succeeded
[xUnit.net 00:06:32.67]       Actual:   Failed
```
