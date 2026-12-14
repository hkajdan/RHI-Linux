# RHI Linux — bureau et paquet x64 (S06)

RHI Linux gère les profils épinglés ReShade + RenoDX pour une sélection de jeux Windows sous Proton. Il ne configure pas Steam et ne modifie pas ses permissions. La fenêtre peut remettre l'URI Steam d'un profil installé et vérifié au gestionnaire du bureau, après confirmation. Ne pas utiliser un profil avec un anti-cheat actif.

## Lancer

Dans le dépôt : `devenv shell -- dotnet run --project RHI.Linux.Desktop`. Le bureau utilise Avalonia et X11 (XWayland sur une session Wayland) ; le CLI reste indépendant de l'interface et de WinUI.

Pour tester le même paquet sans SDK ou shell de développement :

```sh
devenv shell -- bash tools/package-linux.sh /tmp/rhi-package
cd /tmp/rhi-package
sha256sum -c SHA256SUMS
tar -xzf rhi-linux-x64.tar.gz
./rhi-linux-x64/desktop/RHI.Linux.Desktop
./rhi-linux-x64/cli/RHI.Linux.Cli discover --json
```

Le paquet autonome .NET **Linux x86_64/glibc** contient deux exécutables, pas d'installateur, de jeu, de runtime Steam ou de DLL tierces de mods. Il requiert les bibliothèques système usuelles de .NET (ICU, OpenSSL, zlib, etc.) et, pour le bureau, X11, libSM, libICE, fontconfig et des polices. Installations : commande `7zz` ou `7z` accessible au programme, et accès HTTPS aux sources épinglées. L'ouverture de l'URI depuis le CLI requiert `xdg-utils` et une association `steam://`. Sur NixOS un lanceur FHS (`steam-run`) ou un `nix-ld` déjà configuré avec ces bibliothèques est nécessaire ; le paquet ne modifie pas le système. Pas de prise en charge annoncée pour Alpine/musl, ARM, ni exécution dans une sandbox Flatpak de RHI.

## Steam natif et Flatpak

- `discover --json` sépare les sources natives et `com.valvesoftware.Steam` ; le bureau permet de choisir la source. `scan --steam-root <chemin> --json` demeure la lecture explicite historique ; la fenêtre accepte aussi `--steam-root <chemin>`.
- **Library access** sépare la lisibilité de `steamapps` pour l'hôte et le résultat de `flatpak info --file-access=<bibliothèque> com.valvesoftware.Steam`. Ce dernier décrit les permissions statiques, pas la visibilité ou l'état réel du montage dans un processus Steam. Une permission Flatpak ne remonte pas un volume inaccessible sur l'hôte, et l'hôte peut voir un chemin caché de la sandbox.
- Si le chemin est caché ou en lecture seule, vérifier les réglages Flatpak pour **cette bibliothèque seulement**, puis rescanner. RHI ne demande ni ne configure jamais `host`, `home` ou un accès global. Sans résultat Flatpak fiable, le bureau ne propose pas l'installation sur ce volume. La restauration d'un profil géré, effectuée depuis l'hôte, reste indépendante du droit de lecture de Steam.
- `profile launch` passe uniquement `steam://rungameid/<AppID>` au gestionnaire enregistré, qui choisit le client Steam. En présence des deux éditions, vérifier `xdg-mime query default x-scheme-handler/steam` avant tout lancement. Une association absente ou un échec du gestionnaire est signalé, sans lancer un autre client en secours. La remise de l'URI ne prouve ni le démarrage du jeu ni le chargement du mod.

## Parcours de la fenêtre

Le sélecteur supérieur reprend les trois modes de WinUI, avec **Tabs** par défaut comme upstream. Le choix est enregistré dans `$XDG_CONFIG_HOME/rhi/desktop-layout` (par défaut `~/.config/rhi/desktop-layout`). Un changement de mode conserve le jeu et les filtres mais ferme une revue ouverte : elle doit être confirmée à nouveau.

- **Classic+** : liste à gauche, sections empilées et repliables, actions du profil dans **Components**.
- **Tabs** : même liste, onglet **Overview** avec ses cartes **Components** et ses raccourcis **At a glance**, puis onglets thématiques. L’action de profil s’ouvre dans la page.
- **Spotlight** : [bannière, tuiles et carrousel](../images/game_view.png), panneau du profil à droite. Les illustrations sont lues dans le cache Steam sélectionné, sans téléchargement ni modification ; sans jaquette on affiche le nom du jeu.

Dans **Settings**, choisir la source Steam si nécessaire. Sélectionner le jeu, puis **ReShade** ou **RenoDX HDR** pour ouvrir le profil commun aux deux composants. Copier les options de lancement présentes (champ vide si Steam n'en affiche aucune), puis **Review installation**. Examiner les chemins et l'option proposée ; fermer Steam et le jeu et confirmer l'usage hors anti-cheat avant **Install verified files**. Ne pas copier l'option avant d'avoir lu le résultat. Les options restent du ressort de l'utilisateur.

Pour retirer les fichiers du profil, choisir **Review restoration**, vérifier la liste et confirmer. Le moteur vérifie l'inventaire et n'écrase pas une modification externe. Le bureau n'annonce pas un chargement ou du HDR, et n'automatise pas les réglages. Une installation interrompue reste récupérable avec le CLI `profile resume` (cf. [PROTON-PROFILES.md](PROTON-PROFILES.md)).

**Launch** s'active pour un profil installé par RHI. Les fichiers sont à nouveau vérifiés ; les options doivent déjà être configurées dans Steam, et le profil doit rester hors anti-cheat. Le bureau reprend le même chemin `steam://` que le CLI ; il ne choisit pas le client par défaut et ne prouve pas le chargement du jeu.

Les trois dispositions couvrent le parcours S06. Les collections, les réglages de composants, l'édition des illustrations et les autres fonctions WinUI hors périmètre ne sont pas simulées.

Le [statut de validation](ROADMAP.md#passation) distingue NixOS, Linux non-NixOS, Steam Flatpak et Steam Deck (Desktop Mode / Game Mode).
