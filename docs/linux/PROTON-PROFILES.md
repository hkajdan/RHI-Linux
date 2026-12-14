# S04 — ReShade + RenoDX pour Steam/Proton

Profils expérimentaux, uniquement en solo, sans anti-cheat actif. **Chargement DX12 confirmé sur Kingdom Come: Deliverance II. Chargement DX11 confirmé sur Risk of Rain 2, mais le jeu est bloqué avant le menu avec les mods.** Far Cry 3 et FFVII sont validés sur fixtures seulement. Rien ne modifie les options Steam ou un préfixe automatiquement.

| Jeu (AppID) | Profil | Exécutable attendu | Fichiers placés à côté |
|---|---|---|---|
| Far Cry 3 (220240) | DX11, x86, campagne solo | `bin/farcry3_d3d11.exe` | `dxgi.dll`, `renodx-duniaengine.addon32` |
| Final Fantasy VII Remake Intergrade (1462040) | DX12, x64, solo | `End/Binaries/Win64/ff7remake_.exe` | `dxgi.dll`, `renodx-ff7remake.addon64` |
| Kingdom Come: Deliverance II (1771300) | DX12, x64, solo | `Bin/Win64MasterMasterSteamPGO/KingdomCome.exe` | `dxgi.dll`, `renodx-kingdomcome2.addon64` |
| Risk of Rain 2 (632360) | DX11, x64, solo | `Risk of Rain 2.exe` | `dxgi.dll`, `renodx-unityengine.addon64` |

L'exécutable et son type PE sont contrôlés, mais la configuration du jeu doit sélectionner l'API du tableau. Par exemple, le profil Far Cry 3 ne choisit pas le rendu DX11 à la place du jeu/launcher, et le profil FFVII ne doit pas être utilisé avec `-dx11`. Les marqueurs anti-cheat reconnus dans les répertoires inspectés bloquent le profil ; leur absence ne prouve pas l'absence d'anti-cheat. Ne pas désactiver ou contourner une protection.

## Provenance

- [ReShade 6.9.0, full add-on support](https://reshade.me/downloads/ReShade_Setup_6.9.0_Addon.exe) : installeur NSIS extrait par 7-Zip sous Linux, **jamais exécuté**. Seul le membre exact à la racine est extrait sur stdout, avec limite de taille. Aucun shader tiers installé.
- [Wiki officiel RenoDX](https://github.com/clshortfuse/renodx/wiki/Mods) : les liens de ces entrées redirigeaient de `clshortfuse.github.io/renodx` vers `renodx.com`. Le code épingle les URL HTTPS finales des [add-ons Far Cry 3](https://renodx.com/renodx-duniaengine.addon32) [FFVII](https://renodx.com/renodx-ff7remake.addon64) et [KCD II](https://renodx.com/renodx-kingdomcome2.addon64), et refuse les redirections.
- Tailles et SHA-256 de l'installeur, des deux DLL ReShade et des add-ons sont dans `RHI.Linux/Profiles/ProfileCatalog.cs`. Empreintes relevées au téléchargement HTTPS, pas signatures éditeur. Les snapshots sont mutables côté serveur : un changement d'octets entraîne un refus, pas une mise à jour automatique. Risk of Rain 2 utilise le [snapshot Unity générique x64 référencé par le wiki RenoDX](https://notvoosh.github.io/renodx/renodx-unityengine.addon64) (155 663 360 octets) ; le téléchargement et la copie se font en flux, avec stockage binaire contrôlé par SHA-256. Aucun binaire tiers ne figure dans Git.

## Commandes

Depuis `devenv shell` (7-Zip inclus) :

```sh
dotnet run --project RHI.Linux.Cli -- profile verify-assets --appid 1462040 --json
```

Cette commande télécharge et vérifie les artefacts en espace temporaire, **sans racine Steam**. Pour préparer un test réel seulement avec accord explicite, définir `STEAM_ROOT`, `APP_ID` et `CURRENT_OPTIONS` (copie exacte des options de lancement Steam, chaîne vide si aucune). Faire d'abord une prévisualisation :

```sh
dotnet run --project RHI.Linux.Cli -- profile preview --steam-root "$STEAM_ROOT" \
  --appid "$APP_ID" --steam-options "$CURRENT_OPTIONS" --json
```

Le préfixe Proton doit déjà exister, initialisé en lançant le jeu **sans mod**, et l'installation ne doit pas être ambiguë. La prévisualisation présente les destinations, les conflits et une proposition d'options. Elle préserve les arguments compatibles ; les wrappers complexes, options avec opérateurs shell et overrides existants non équivalents restent à arbitrer manuellement. Aucun accès à `localconfig.vdf` par le CLI. Pour Risk of Rain 2, la proposition ajoute `-force-d3d11` après `%command%` et refuse un réglage de moteur graphique contradictoire.

- `profile install` : mêmes arguments que `preview`, plus `--confirm-offline`, une fois le jeu et Steam arrêtés. Télécharge, vérifie et installe uniquement via la transaction S03. Un proxy/add-on existant ou une configuration ReShade existante peut bloquer le parcours ; aucun fichier étranger n'est écrasé.
- `profile launch` : mêmes arguments et confirmation, avec la valeur effectivement appliquée **manuellement dans Steam** passée à `--steam-options`. Vérifie l'inventaire et ouvre `steam://rungameid/<AppID>`, sans appeler Wine ni la DLL directement. La chaîne donnée par l'utilisateur n'est pas relue depuis Steam. La commande distingue `handlerExited` et `handlerStillRunning` : un gestionnaire qui reste vivant au démarrage de Steam n'est pas tué ni signalé comme un échec. Aucun de ces états ne prouve que le jeu est lancé.
- `profile resume` ou `profile remove` : mêmes racine, AppID et `--json`, sans `--steam-options`. `resume` nécessite aussi `--confirm-offline`. `remove` retire uniquement les deux fichiers possédés et vérifiés par la transaction, sans téléchargement. Conserver le préfixe identifié et la sauvegarde jusqu'à la fin de la restauration.

Codes de sortie : `0` succès, `1` erreur d'artefact/système, `2` arguments invalides, `3` refus de transaction ou de profil. `scan` et `plan` restent en lecture seule.

## Validation réelle

**Kingdom Come: Deliverance II — DX12/x64, GE-Proton11-18, RTX 5080 (pilote Linux 620.85.02).** ReShade `6.9.0.2243` s'est initialisé via `dxgi.dll` ; le log atteste le chargement de `renodx-kingdomcome2.addon64`, l'enregistrement de RenoDX `0.2026.1112.413` et des remplacements de pipelines D3D12. Après fermeture du jeu par l'utilisateur, l'option Steam temporaire a été retirée et les deux DLL désinstallées. La comparaison du dossier cible ne détecte aucun fichier initial perdu ou modifié ; seul `ReShade.log`, généré par l'essai, a été laissé comme preuve. Rendu et HDR non confirmés.

**Risk of Rain 2 — DX11/x64, GE-Proton 11-18, RTX 5080 (pilote 620.85.02).** Unity a créé un périphérique Direct3D 11 (feature level 11.1), et le journal montre ReShade `6.9.0.2243` et RenoDX Unity `0.2026.1210.26` chargés. L'écran est toutefois resté à 1 % avec le profil, tandis que le témoin sans mod en DX11 a atteint la cinématique. Les deux DLL ont été retirées et les options Steam remises à vide. Le jeu a généré des fichiers au lancement, et le témoin a régénéré `ConVarNames.txt` ; on ne les a pas écrasés ni effacés. Cette combinaison ne doit pas être présentée comme jouable : il reste à isoler ReShade de l'add-on ou à valider un autre jeu DX11.

Après accord sur les jeux, leurs chemins et les écritures, valider un jeu à la fois :

1. Noter jeu/AppID, Proton, GPU et options Steam d'origine. Relever l'état initial des fichiers du dossier cible et confirmer le mode solo et l'API prévue.
2. Installer, appliquer les options dans Steam avec accord, lancer via Steam. Conserver la preuve du chargement ReShade **et** de l'add-on RenoDX (log ou overlay). Noter séparément qualité de l'image et HDR ; ni le lancement ni le chargement ne prouvent le HDR.
3. Fermer le jeu, retirer le profil et restaurer exactement les options Steam d'origine. Comparer à l'état initial. ReShade et RenoDX peuvent créer INI, logs ou autres fichiers pendant le jeu : ils ne sont **pas** attribués à RHI, et leur retrait éventuel nécessite identification par rapport à l'état initial et accord distinct. Ne pas effacer de fichier préexistant.

`python3 tools/test-linux-profile-smoke.py` reproduit le téléchargement, l'installation, la réapplication et le retrait des véritables artefacts sur des bibliothèques jetables, sans lancement. Ce test réseau est volontairement hors CI : les tests CI compilent et extraient des fixtures locales sans dépendre de snapshots externes.
