# RHI Linux — sessions de développement Pi

**Point de départ :** RankFTW/RHI [2.9.6.9](https://github.com/RankFTW/RHI/releases/tag/RHI-2.9.6.9), commit `658c4b1971d9c3850eb62b607d89951c69eb1c68`. Branche de portage `linux/main`, remotes `origin` (fork) et `upstream` (RankFTW). Le fork de wizardkof sert de référence, pas de base à fusionner.

**Cible :** une application Linux native pour les jeux **Windows sous Proton/Wine**. Partager la logique C# avec WinUI, isoler les effets Linux et conserver les tests Windows. Les jeux Linux natifs, Xbox/Game Pass local, les API de pilote Windows et les contournements d'anti-cheat ne font pas partie de cette cible.

## Reprendre dans Pi

Depuis la racine : `devenv test` valide le shell ; `devenv shell` entre dans l'environnement. Pour démarrer : « Exécute S01 dans `docs/linux/ROADMAP.md`. Arrête-toi à sa validation et consigne la passation. »

Une session Pi = un lot ci-dessous. Plusieurs sessions peuvent être nécessaires si un lot se révèle plus gros : scinder plutôt que feindre la validation. En fin de session, ajouter à la **Passation** : statut (`fait`, `partiel`, `bloqué`), fichiers/choix, validations exécutées et résultats, validations encore dues, et premier pas suivant. Une preuve matérielle manquante reste « non testée » ; elle ne bloque que les affirmations ou la publication concernées.

| Session | Dépendances | Résultat attendu | Statut |
|---|---|---|---|
| S01 | — | Scanner Steam local, lecture seule et CI Linux | À faire |
| S02 | S01 | Catalogue et analyse PE partagés ; commande `plan` | À faire |
| S03 | S02 | Transactions de fichiers et reprise après interruption | À faire |
| S04 | S03 | Premier ReShade + RenoDX vérifié sous Proton | À faire |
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

- **Préparation — fait :** fork `hkajdan/RHI-Linux` créé, branche locale `linux/main` au tag stable et remotes vérifiés. `devenv test` passe ; le shell utilise .NET SDK `10.0.403`, épinglé par `devenv.lock`. `git diff --check` passe sur le diff suivi. Aucun build RHI ni chantier S01 lancé. Prochaine action : S01, commencer par isoler la lecture VDF/ACF et choisir les fixtures.
