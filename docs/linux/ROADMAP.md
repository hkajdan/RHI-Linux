# RHI Linux — sessions de développement Pi

**Point de départ :** RankFTW/RHI [2.9.6.9](https://github.com/RankFTW/RHI/releases/tag/RHI-2.9.6.9), commit `658c4b1971d9c3850eb62b607d89951c69eb1c68`. Branche de portage `linux/main`, remotes `origin` (fork) et `upstream` (RankFTW). Le fork de wizardkof sert de référence, pas de base à fusionner.

**Cible :** une application Linux native pour les jeux **Windows sous Proton/Wine**. Partager la logique C# avec WinUI, isoler les effets Linux et conserver les tests Windows. Les jeux Linux natifs, Xbox/Game Pass local, les API de pilote Windows et les contournements d'anti-cheat ne font pas partie de cette cible.

## Reprendre dans Pi

Depuis la racine : `devenv test` valide le shell ; `devenv shell` entre dans l'environnement. Pour démarrer : « Exécute S01 dans `docs/linux/ROADMAP.md`. Arrête-toi à sa validation et consigne la passation. »

Une session Pi = un lot ci-dessous. Plusieurs sessions peuvent être nécessaires si un lot se révèle plus gros : scinder plutôt que feindre la validation. En fin de session, ajouter à la **Passation** : statut (`fait`, `partiel`, `bloqué`), fichiers/choix, validations exécutées et résultats, validations encore dues, et premier pas suivant. Une preuve matérielle manquante reste « non testée » ; elle ne bloque que les affirmations ou la publication concernées.

| Session | Dépendances | Résultat attendu | Statut |
|---|---|---|---|
| S01 | — | Scanner Steam local, lecture seule et CI Linux | Fait (CI Ubuntu et Windows verte) |
| S02 | S01 | Catalogue et analyse PE partagés ; commande `plan` | Fait (CI Ubuntu et Windows verte) |
| S03 | S02 | Transactions de fichiers et reprise après interruption | Fait (CI Ubuntu verte) |
| S04 | S03 | Premier ReShade + RenoDX vérifié sous Proton | Partiel (DX12 réel validé sur KCD II ; DX11 restant) |
| S05 | S04 | Répétition de synchronisation + catalogue versionné | À faire |
| S06 | S05 | Steam Flatpak, paquet x64, première UI native | À faire |
| S07 | S06 | Configurations, profils, mises à jour et mode sans mods | À faire |
| S08 | S07 | OptiScaler, Luma, DXVK, Vulkan, DLSS | À faire |
| S09 | S06 | Heroic, Lutris et préfixes Wine personnalisés | À faire |
| S10 | S06 | Diagnostic HDR et validation matérielle | À faire |
| S11 | S07–S10 | Release, matrice de parité et fonctionnalités secondaires | À faire |

### S01 — Scanner Steam en lecture seule

- Créer le minimum de projets `net10.0` pour l'adaptateur Linux, le CLI Linux indépendant de WinUI et les tests. Documenter les responsabilités et dépendances ; pas encore de grand déplacement de code.
- Implémenter `scan --steam-root <chemin> --json` sur Steam natif : lire `libraryfolders.vdf` et les `appmanifest_*.acf`, retourner AppID, bibliothèque et répertoire du jeu, avec statut explicite pour les préfixes absents ou incertains. Réutiliser le parseur upstream s'il s'isole par un petit changement ; sinon documenter ce qui l'empêche. Ne pas supposer que le préfixe est sous la racine Steam principale.
- Ajouter un job Linux qui teste les projets explicitement (pas la solution WinUI). Laisser la CI Windows en place ; vérifier que la branche de portage et les futurs chemins du cœur seront testés côté Windows lorsqu'ils seront concernés.
- **Validation :** exécuter les tests .NET des nouveaux projets et le CLI sur une fixture avec bibliothèque externe et chemin avec espaces ; couvrir manifestes incomplets/invalides, préfixes ambigus, AppID dupliqués et résultat déterministe. Comparer un instantané avant/après de la fixture pour prouver l'absence d'écriture. Un scan réel n'est qu'un contrôle en lecture seule, si Steam est disponible.
- **Hors périmètre :** extraction du catalogue, écriture, téléchargement, lancement, HDR, UI, Flatpak.

### S02 — Cœur partagé et plan explicable

- Auditer les dépendances de `ManifestService`, des modèles/normaliseurs, de `PeHeaderService` et de `GraphicsApiDetector`. Extraire les parties neutres progressivement ; faire consommer les mêmes règles à Windows et à Linux.
- Ajouter un snapshot de test épinglé à la stable et `plan` : jeu, chemin d'exécutable, architecture PE, API présumée, mod, fichiers candidats, risques et raisons d'un refus. Identifier les ambiguïtés et laisser le choix à l'utilisateur au lieu de deviner.
- **Validation :** tests avec manifestes réels épinglés, champs inconnus requis/facultatifs et PE x86/x64 ; résultats métier comparés sur les mêmes fixtures Windows/Linux ; build WinUI et tests upstream sur runner Windows. Le CLI ne crée ni dossier de jeu ni cache de téléchargement dans ce parcours.

### S03 — Déploiement réversible sur fixtures

- Définir plan, inventaire de propriété, vérification des empreintes, stockage XDG et journal persistant. Verrouiller par installation/préfixe, détecter les modifications externes avant application/restauration ; conserver les sauvegardes quand une restauration échoue.
- Appliquer un plan de test, reprendre après interruption et désinstaller sans connaître le type du mod. Refuser les chemins hors des racines validées, les collisions non arbitrées et les états ambigus.
- **Validation :** tests fichier étranger, fichier modifié après installation, lien symbolique sortant, exécutions concurrentes, panne pendant copie et pendant restauration, reprise dans un second processus. Vérifier les octets restaurés et que la réapplication identique ne réécrit rien. Pas d'essai sur une installation utilisateur.

### S04 — Première verticale ReShade + RenoDX

- Télécharger et extraire les versions contrôlées depuis leurs sources officielles ; ajouter le profil ReShade + RenoDX pour une sélection D3D11/D3D12 hors anti-cheat. Établir le proxy approprié par jeu et présenter les changements d'options sans écraser celles déjà présentes. Lancer via Steam, pas via un Wine générique.
- **Validation :** fixture d'extraction, sélection x86/x64, conflit de proxy, options existantes et intégrité des fichiers. Avec accord de l'utilisateur, tester sur un jeu D3D11 et un D3D12 : installation, preuve de chargement, retour à l'état initial. Documenter le couple jeu/runner/GPU et les limites ; ne pas assimiler chargement et HDR.

### S05 — Prouver la maintenance upstream

- Rejouer l'intégration d'un second tag stable dans une branche de test, ou une transition historique si aucun nouveau tag n'existe. Consigner les conflits par module et proposer des extractions upstream courtes quand elles réduisent durablement le diff.
- Séparer la source logicielle et le catalogue : commit/empreinte, dernier snapshot valide et politique de compatibilité. Préparer un modèle de PR de synchronisation et une matrice versionnée (`partagé`, `adapté et validé`, `non testé`, `non applicable`), sans publier automatiquement.
- **Validation :** Linux et Windows passent après la répétition ; panne réseau, manifeste invalide et champ incompatible ne déclenchent aucune écriture de mod ; un plan peut être rattaché à un tag logiciel et un snapshot de données. Si l'intégration oblige à dupliquer une règle, revenir sur la séparation du code avant d'élargir la parité.

### S06 — Steam Flatpak, distribution et UI

- Ajouter la découverte Steam Flatpak et les diagnostics d'accès aux volumes externes, sans demander d'accès global au système de fichiers. Vérifier l'ouverture par URI Steam et les erreurs si le gestionnaire n'est pas là.
- Créer une UI Avalonia minimale sur les mêmes services : bibliothèque, détails, plan, confirmation, résultat et restauration. Produire un premier artefact Linux x64 à tester hors du shell de développement.
- **Validation :** Steam natif/Flatpak, volume visible d'un seul côté, échec de permissions compréhensible ; installation et restauration identiques via CLI et UI ; lancer l'artefact sur NixOS et un desktop non-NixOS. Sur Deck, noter séparément Desktop Mode et Game Mode ; ne pas toucher à la partition système.

### S07 — Profils, composants et mises à jour sûres

- Porter canaux ReShade, presets, shaders/add-ons, réglages INI, état par jeu et profils. Implémenter l'inventaire et les commandes de mise à jour, *Update All* et mode sans mods ; ne jamais désinstaller des fichiers tiers par déduction du seul nom.
- **Validation :** réinstallation identique, version conservée, upgrade, changement d'INI utilisateur, dépendance commune à deux jeux et échec d'une mise à jour sur un seul jeu. Vérifier les restaurations par jeu et l'absence de changement sur le second jeu.

### S08 — Étendre les chaînes graphiques

- Traiter séparément OptiScaler/Luma, DXVK + Lilium, le chemin D3D9, puis Vulkan, DLSS/Streamline et les mods additionnels (ASI, REFramework, DLL personnalisées). Scinder en sous-sessions par chaîne si besoin. Respecter les règles de coexistence ; ne pas remplacer le DXVK de Proton par défaut ni enregistrer de couche Vulkan globale sur l'hôte.
- **Validation :** tests de collision et d'ordre de chargement par chaîne, une preuve de chargement et un rollback sur une combinaison réelle avant de la déclarer prise en charge. Pour DLSS/FG, distinguer la DLL installée de l'option effectivement active. Pas d'équivalence NVAPI/DRS supposée.

### S09 — Autres lanceurs et préfixes partagés

- Ajouter des adaptateurs Heroic et Lutris, puis le lancement Wine manuel et les raccourcis non-Steam si le runner/préfixe sont déterminables. Utiliser les identités natives de chaque launcher et autoriser la résolution manuelle.
- **Validation :** fixtures pour installations ambiguës et préfixe partagé ; un jeu réel par lanceur officiellement pris en charge. Lancer avec le runner prévu et prouver qu'un override par jeu ne fuit pas vers le second jeu. Pas de fallback global silencieux.

### S10 — HDR comme capacité vérifiée

- Diagnostiquer écran, compositeur/session, GPU, runner/API et état observé. Afficher `inconnu` faute de preuve. Proposer des réglages réversibles par jeu quand ils sont documentés et vérifiés ; pas de Gamescope imbriqué automatiquement sur Deck.
- **Validation :** tester SDR et HDR sur les configurations accessibles (KDE, GNOME, Gamescope desktop, Deck Game Mode) ; consigner le signal observé indépendamment du chargement ReShade. Publier les cas non testés et les échecs au lieu de les extrapoler.

### S11 — Préparer une release et traiter les écarts

- Prioriser collections, notes, images, suivi et contrôleurs selon la matrice ; overlay, MCP optionnel et fonctions expérimentales en lots séparés si nécessaire. Pour MCP, réutiliser les contrats CLI avec permissions minimales.
- Auditer provenance/licences des composants tiers et les flux réseau. Identifier chaque artefact par son commit fork, tag/SHA upstream et catalogue ; préparer les checksums, notes et procédure de retour arrière.
- **Validation :** CI Linux/Windows, vérification du paquet sur hôte propre, non-régression d'un update/downgrade et matrice publique par jeu/API/runner/GPU/session, avec quatre niveaux distincts : installé, chargé, image correcte, HDR confirmé. Pas de publication sans accord.

## Passation

- **Préparation — fait :** fork `hkajdan/RHI-Linux` créé, branche de portage `linux/main` issue du tag stable, remotes vérifiés. `devenv test` passe ; le shell utilise .NET SDK `10.0.403`, épinglé par `devenv.lock`. Le socle a été publié avant S01 : `git diff --cached --check` puis `git commit` (`461279ef`), et `git push -u origin linux/main` avec le helper GitHub CLI après un premier échec HTTPS sans helper.
- **S01 — fait (validé localement) :** `RHI.Linux/` (lecteur textuel KeyValues et adaptation Steam), `RHI.Linux.Cli/` (contrat JSON), `RHI.Linux.Tests/`, `tools/test-linux-scan.py`, [STEAM-SCAN.md](STEAM-SCAN.md), `.github/workflows/{ci,ci-linux}.yml` et `.gitignore` (artefacts .NET des trois projets). Le lecteur upstream était composé de recherches regex sans validation structurelle ; aucun code WinUI n'a été déplacé. Les filtres des deux workflows couvrent `linux/main` et `RHI.Core/**` pour la future extraction ; les étapes Windows sont inchangées.
  - **Validation exécutée dans `devenv shell` :** `dotnet build RHI.Linux.Cli/RHI.Linux.Cli.csproj --verbosity minimal` (0 avertissement, 0 erreur) ; `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal` (14/14) ; `python3 tools/test-linux-scan.py` (bibliothèque externe, chemins avec espaces, JSON identique sur deux scans, codes de sortie et instantané inchangé : arborescence, contenu, modes, tailles et mtimes). Tests unitaires : manifestes incomplets/invalides, préfixes absents/incertains/ambigus et AppID dupliqués.
  - **Autres contrôles :** `git diff --check` et le contrôle équivalent des nouveaux fichiers (`git diff --no-index --check`) ne signalent rien après exclusion des artefacts .NET. `nix run nixpkgs#actionlint -- .github/workflows/ci.yml .github/workflows/ci-linux.yml` passe. `dotnet run --no-build --project RHI.Linux.Cli/RHI.Linux.Cli.csproj -- scan --steam-root "$HOME/.local/share/Steam" --json` (sortie agrégée par `jq`) a lu 21 manifestes réels sans diagnostic : 14 préfixes trouvés, 6 absents, 1 incertain. Aucun jeu lancé ni préfixe modifié.
  - **Publication et CI :** S01 commité et poussé sur `origin/linux/main` (`5a0b7d7d`). `gh api repos/hkajdan/RHI-Linux/commits/5a0b7d7d/check-runs` confirme les jobs [Ubuntu](https://github.com/hkajdan/RHI-Linux/actions/runs/49282029454/job/151627055904) et [Windows](https://github.com/hkajdan/RHI-Linux/actions/runs/49282029470/job/151627055271) réussis. Flatpak et préfixes personnalisés restent hors périmètre S01.
- **S02 — fait :** `RHI.Core/` rassemble les modèles et le normaliseur du catalogue, la lecture PE, les règles graphiques communes et les décisions du plan. `RenoDXCommander/` garde WinUI, le réseau/cache du catalogue et le cache graphique. `RHI.Linux/SteamPlanner.cs` et `RHI.Linux.Cli/Program.cs` exposent la prévisualisation ReShade DX11/DX12 et la référence RenoDX si un snapshot explicite existe. Le CLI refuse les choix non arbitrés, les exécutables hors du dossier ou derrière un lien, et les cibles occupées. Le manifeste stable exact, les tests partagés et les tests Linux sont dans `RHI.Linux.Tests/`. La solution WinUI, les workflows et les outils de contrôle du manifeste suivent les nouveaux chemins. Contrat et provenance : [MOD-PLAN.md](MOD-PLAN.md).
  - **Validation exécutée dans `devenv shell` (.NET `10.0.403`) :** `dotnet build RHI.Linux.Cli/RHI.Linux.Cli.csproj --verbosity minimal` (0 avertissement, 0 erreur) ; `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal` (27/27 : entre autres fixture épinglée, champs requis/facultatifs, PE x86/x64, imports directs et différés, chemins et collisions) ; `python3 tools/test-linux-scan.py` (scan, plan refusé et plan proposé ; JSON déterministe, codes de sortie et instantané inchangé) ; `python3 tools/check-manifest.py` (trois manifestes OK) ; `dotnet sln RenoDXCommander.sln list` (cœur reconnu, pas un build Windows).
  - **Autres contrôles :** `nix run nixpkgs#actionlint -- .github/workflows/ci.yml .github/workflows/ci-linux.yml .github/workflows/manifest-check.yml` passe. S02 n'a été testé que sur fixtures ; aucun jeu lancé ni fichier de Steam réel modifié.
  - **Publication et CI :** `7363984c` (cœur) et `727d2b54` (`plan`, fixtures, passation) poussés sur `origin/linux/main` après `git diff --check`, les commandes de validation locale ci-dessus et `actionlint`. `gh api …/commits/<SHA>/check-runs`, `gh run watch --repo hkajdan/RHI-Linux 49283901471 --exit-status` et `gh run view … --log` confirment les checks réussis sur `727d2b54` : [Ubuntu](https://github.com/hkajdan/RHI-Linux/actions/runs/49283901473) (27/27 et fixture CLI inchangée), [Windows](https://github.com/hkajdan/RHI-Linux/actions/runs/49283901471) (builds WinUI et RHI.Cli x64, 1 803/1 803 dont les tests partagés), et [manifestes](https://github.com/hkajdan/RHI-Linux/actions/runs/49283901774).
  - **Restant :** aucune validation S02 due. Le chargement sous Proton, les transactions et l'installation ne font pas partie de cette session.
- **S03 — fait (fixtures locales) :** `RHI.Linux/Transactions/{FileTransactionStore,LinuxTransactionDirectory}.cs` sépare le journal et l'inventaire XDG des opérations Linux ancrées à des descripteurs. `RHI.Linux.Tests/{FileTransactionTests,TransactionFixtureProcess}.cs` vérifie les cas normaux et arrête de force un second processus sur des fixtures. Les `.csproj` ne rendent le point d'entrée de test disponible que dans l'assembly de test ; le CLI de distribution reste en lecture seule. Contrat et limites : [FILE-TRANSACTIONS.md](FILE-TRANSACTIONS.md).
  - **Validation exécutée dans `devenv shell` (.NET `10.0.403`) :** `dotnet build RHI.Linux.Cli/RHI.Linux.Cli.csproj --verbosity minimal` (0 avertissement, 0 erreur) ; `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal` (48/48 avec `/tmp` sur Btrfs) ; `TMPDIR=/dev/shm dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --no-build --filter FullyQualifiedName~FileTransactionTests --verbosity minimal` (21/21 sur tmpfs) ; `python3 tools/test-linux-scan.py` (JSON déterministe et fixture inchangée) ; `python3 tools/check-manifest.py` (3/3). Vérifiés : conflits de noms et d'empreintes, refus des liens, sauvegardes conservées, verrou concurrent par installation/préfixe, reprise du journal et reprise de copie/restauration après arrêt forcé, octets et mode restaurés, réapplication sans réécriture.
  - **Publication et CI :** `5a6e7b0a` poussé sur `origin/linux/main` ; `gh api …/commits/<SHA>/check-runs` et `gh run view 49287540365 --job 151646101558 --log` confirment [Ubuntu vert](https://github.com/hkajdan/RHI-Linux/actions/runs/49287540365), 48/48 tests et fixture CLI inchangée. Aucun chemin Windows ou partagé modifié, donc pas de job Windows déclenché pour S03.
  - **Restant hors validation S03 :** pas de test après coupure d'alimentation ni sur une installation Steam réelle.
- **S04 — partiel (fixtures et chargement DX12 réel validés ; DX11 restant) :** `RHI.Linux/Profiles/` épingle ReShade 6.9.0 Addon, l'add-on Far Cry 3 (DX11/x86) et l'add-on FFVII Remake Intergrade (DX12/x64). `RHI.Linux.Cli/ProfileCommands.cs` expose `profile verify-assets|preview|install|resume|remove|launch` ; `install` passe par S03 et `launch` n'utilise que l'URI Steam. Les options sont proposées, jamais éditées. Les conflits et marqueurs anti-cheat connus provoquent un refus. `RHI.Linux/Transactions/` porte la limite à 8 Mio par fichier (16 Mio au total) et valide l'identité des racines et l'inventaire avant d'agir. `devenv.nix` et la CI Linux fournissent 7-Zip ; aucun binaire tiers embarqué. Contrat et provenance : [PROTON-PROFILES.md](PROTON-PROFILES.md).
  - **Validation exécutée dans `devenv shell` (.NET `10.0.403`, 7-Zip `26.04`) :** `dotnet build RHI.Linux.Cli/RHI.Linux.Cli.csproj --verbosity minimal` (0 avertissement, 0 erreur) ; `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal` (62/62, dont `ProfileWorkflowTests.cs` : extraction x86/x64, empreintes, conflits, options et restauration) ; `python3 tools/test-linux-scan.py` (scan/plan en lecture seule) ; `python3 tools/check-manifest.py` (3/3) ; `profile verify-assets` pour les AppID `220240` et `1462040` (sources HTTPS et empreintes validées) ; `python3 tools/test-linux-profile-smoke.py` (CLI réel, DLL officielles installées, empreintes vérifiées, réapplication sans changement et retrait sur deux bibliothèques jetables, sans lancement).
  - **Autres contrôles :** `nix run nixpkgs#actionlint -- .github/workflows/ci-linux.yml` et contrôle du diff passent. S04 commité localement, pas de push ni de CI distante S04.
  - **KCD II, candidat DX12 demandé :** AppID `1771300`, exécutable Steam `Bin/Win64MasterMasterSteamPGO/KingdomCome.exe`, add-on officiel RenoDX x64 épinglé à `a2a1c37fbfde8f0e3d11c5c07b60118d211959ae32e4123b474dfc1492b55db3`. Dans `devenv shell`, le build CLI passe, `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal` passe à 63/63, `python3 tools/test-linux-profile-smoke.py` installe puis retire les artefacts vérifiés sur les trois fixtures. `profile preview --steam-root "$HOME/.local/share/Steam" --appid 1771300 --steam-options "" --json` confirme en lecture seule une installation x64 unique, un préfixe et aucune collision signalée. Steam était ouvert ; aucune option de lancement KCD II préexistante relevée. GPU observé : GeForce RTX 5080 (620.85.02) ; runner à confirmer lors du lancement.
  - **Essai réel DX12 autorisé :** `steam -shutdown`, `profile install`, ajout temporaire de la seule option `WINEDLLOVERRIDES="dxgi=n,b" %command%` de l'AppID `1771300`, puis `profile launch` via Steam. Sur KCD II build Steam `23914554`, GE-Proton11-18 et RTX 5080 (pilote Linux `620.85.02`), `ReShade.log` confirme ReShade `6.9.0.2243` chargé via `dxgi.dll`, `Registered add-on "RenoDX" v0.2026.1112.413` et des événements de remplacement D3D12. Aucune sauvegarde chargée par le test ; rendu et signal HDR non vérifiés.
  - **Retour :** jeu fermé par l'utilisateur ; `steam -shutdown`, suppression de la seule option temporaire, `profile remove` (inventaire `removed`, deux DLL retirées), redémarrage Steam sans jeu et vérification de l'option absente. Comparaison avant/après du dossier de l'exécutable : aucun fichier initial modifié ou retiré ; seul `ReShade.log` créé pendant l'essai reste en place comme preuve. SHA-256 de la copie du journal : `8f7d552f05750be497afeed37ee2b6fd87a635b105662749fd393a0146c03323`.
  - **Correction après essai :** `xdg-open` avait bien remis l'URI à Steam, mais son processus restait actif jusqu'au délai. Le CLI distingue maintenant gestionnaire sorti et encore actif, sans le tuer ni déclarer de faux échec. `dotnet build RHI.Linux.Cli/RHI.Linux.Cli.csproj --verbosity minimal`, `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal` (64/64) et `python3 tools/test-linux-scan.py` passent dans `devenv shell`. Correction validée sur fixture, pas de second lancement réel. S04 reste local.
  - **Restant :** choisir et autoriser un jeu DX11 pour le même cycle et vérifier la CI après publication. Ne pas démarrer S05.
