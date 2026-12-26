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
