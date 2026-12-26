# Tests manuels sur un vrai Windows

La CI teste la logique, les appels Windows dans des dossiers temporaires et le rendu des écrans. Elle ne peut pas tester ce qui suit.
**Commencez sur un PC de test ou une machine virtuelle, avec une sauvegarde.** Notez la version de Windows et le résultat.

## 1. Lancement
- [ ] Double-clic sur le `.exe` seul dans un dossier : la fenêtre s'ouvre sans demander d'accord administrateur.
- [ ] Second lancement : la fenêtre existante revient devant.
- [ ] Mise à l'échelle 100, 150 et 200 % ; changement d'écran ; thème clair, sombre, système, contraste élevé.
- [ ] Tout l'écran Accueil et un récapitulatif au clavier seul, puis avec le Narrateur.

## 2. Diagnostic
- [ ] Type (SSD ou disque dur), taille et lettres de chaque disque : comparer avec le Gestionnaire de disques.
- [ ] Santé : comparer avec CrystalDiskInfo, sur un disque NVMe et un disque SATA, avant et après « plus de détails ».
- [ ] Mémoire, carte graphique et sa mémoire, version de Windows, durée depuis le démarrage : comparer avec le Gestionnaire des tâches.
- [ ] Lecteur réseau déconnecté et lecteur DVD vide : l'analyse ne se bloque pas.
- [ ] Rapport HTML et JSON : ni nom d'utilisateur, ni nom du PC, ni chemin.

## 3. Espace disque
- [ ] Analyse complète de C: : durée, fluidité, Annuler réagit tout de suite.
- [ ] Total proche de ce qu'affiche l'Explorateur ; l'écart est expliqué.
- [ ] OneDrive avec fichiers « en ligne uniquement » : aucun téléchargement déclenché.
- [ ] « Afficher dans l'Explorateur » sélectionne le bon fichier.

## 4. Nettoyage
- [ ] Fenêtre d'accord Windows : refuser, puis accepter. Refuser ne casse rien et c'est expliqué.
- [ ] Même essai depuis un compte standard, avec un autre compte administrateur.
- [ ] Caches de Chrome, Edge et Firefox : mots de passe, connexions, historique et favoris intacts après réouverture.
- [ ] Une installation de logiciel en cours pendant le nettoyage des temporaires : elle aboutit.
- [ ] Corbeille avec éléments sur C: et sur un disque USB : seuls les disques annoncés sont vidés.
- [ ] Cache Windows Update : la recherche de mises à jour fonctionne ensuite ; services dans leur état d'origine.
- [ ] DISM : progression, fin correcte, redémarrage signalé si nécessaire.
- [ ] Windows.old réel (machine virtuelle mise à niveau) : fichiers personnels signalés, suppression complète.
- [ ] Point de restauration : créé et visible dans Windows ; message clair si la protection est désactivée.
- [ ] Mise en veille prolongée : désactiver, réactiver, annuler depuis l'Historique.

## 5. Déplacement (avec des copies de fichiers sans valeur d'abord)
- [ ] Vidéos vers un second disque interne : l'Explorateur, l'accès rapide et les applications suivent.
- [ ] Dates, droits, fichiers cachés, noms longs et accents conservés.
- [ ] « Revenir en arrière » avant confirmation, puis après avoir créé un fichier dans le nouvel emplacement : ce fichier est conservé et signalé.
- [ ] Confirmation : les originaux disparaissent, C: gagne la place annoncée.
- [ ] Fermer l'application, puis couper le courant de la machine virtuelle pendant la copie : au redémarrage, reprise et annulation fonctionnent.
- [ ] Débrancher un disque USB pendant la copie, puis pendant la confirmation : rien n'est perdu, le message est exact.
- [ ] Documents dans OneDrive : déplacement refusé avec une explication.
- [ ] Fichier ouvert dans Word : signalé avec le nom du programme.
- [ ] Disque de destination presque plein, disque exFAT, même disque physique : avertissement ou blocage attendu.
- [ ] Jeux Steam et Epic détectés ; les étapes affichées correspondent au lanceur actuel.

## 6. Démarrage et historique
- [ ] Désactiver puis réactiver un programme : même état dans le Gestionnaire des tâches, et effet réel après redémarrage.
- [ ] Même essai avec un programme commun à tous les utilisateurs, une application du Store et une tâche planifiée.
- [ ] Antivirus et outils Windows non modifiables.
- [ ] Historique, annulation en un clic, rapport avant/après.
