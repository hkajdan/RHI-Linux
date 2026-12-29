# S04 — ReShade + RenoDX pour Steam/Proton

Profils expérimentaux, uniquement en solo, sans anti-cheat actif. **Chargement DX12 confirmé sur Kingdom Come: Deliverance II. Chargement DX11 confirmé sur Risk of Rain 2, mais le jeu est bloqué avant le menu avec les mods.** Far Cry 3 et FFVII sont validés sur fixtures seulement. RDR1 est validé sur fixtures, installé et chargé dans l’installation réelle ; **image correcte, HDR actif et overlay End confirmés par l’utilisateur**. Seul le retrait réel n’est pas testé. Rien ne modifie les options Steam ou un préfixe automatiquement.

| Jeu (AppID) | Profil | Exécutable attendu | Fichiers placés à côté |
|---|---|---|---|
| Far Cry 3 (220240) | DX11, x86, campagne solo | `bin/farcry3_d3d11.exe` | `dxgi.dll`, `renodx-duniaengine.addon32` |
| Final Fantasy VII Remake Intergrade (1462040) | DX12, x64, solo | `End/Binaries/Win64/ff7remake_.exe` | `dxgi.dll`, `renodx-ff7remake.addon64` |
| Kingdom Come: Deliverance II (1771300) | DX12, x64, solo | `Bin/Win64MasterMasterSteamPGO/KingdomCome.exe` | `dxgi.dll`, `renodx-kingdomcome2.addon64` |
| Red Dead Redemption (2668510) | DX12, x64, solo, overlay **End** | `RDR.exe` | `dxgi.dll`, `renodx-rdr1.addon64` |
| Risk of Rain 2 (632360) | DX11, x64, solo | `Risk of Rain 2.exe` | `dxgi.dll`, `renodx-unityengine.addon64` |

L'exécutable et son type PE sont contrôlés, mais la configuration du jeu doit sélectionner l'API du tableau. Par exemple, le profil Far Cry 3 ne choisit pas le rendu DX11 à la place du jeu/launcher, et le profil FFVII ne doit pas être utilisé avec `-dx11`. Les marqueurs anti-cheat reconnus dans les répertoires inspectés bloquent le profil ; leur absence ne prouve pas l'absence d'anti-cheat. Ne pas désactiver ou contourner une protection.

## Provenance

- [ReShade 6.9.0, full add-on support](https://reshade.me/downloads/ReShade_Setup_6.9.0_Addon.exe) : installeur NSIS extrait par 7-Zip sous Linux, **jamais exécuté**. Seul le membre exact à la racine est extrait sur stdout, avec limite de taille. Aucun shader tiers installé.
- [Wiki officiel RenoDX](https://github.com/clshortfuse/renodx/wiki/Mods) : les liens de ces entrées redirigeaient de `clshortfuse.github.io/renodx` vers `renodx.com`. Le code épingle les URL HTTPS finales des [add-ons Far Cry 3](https://renodx.com/renodx-duniaengine.addon32) [FFVII](https://renodx.com/renodx-ff7remake.addon64) et [KCD II](https://renodx.com/renodx-kingdomcome2.addon64), et refuse les redirections.
- Tailles et SHA-256 de l'installeur, des deux DLL ReShade et des add-ons sont dans `RHI.Linux/Profiles/ProfileCatalog.cs`. Empreintes relevées au téléchargement HTTPS, pas signatures éditeur. Les snapshots sont mutables côté serveur : un changement d'octets entraîne un refus, pas une mise à jour automatique. Risk of Rain 2 utilise le [snapshot Unity générique x64 référencé par le wiki RenoDX](https://notvoosh.github.io/renodx/renodx-unityengine.addon64) (155 663 360 octets) ; le téléchargement et la copie se font en flux, avec stockage binaire contrôlé par SHA-256. Aucun binaire tiers ne figure dans Git.

**RDR1 :** le profil épingle le [snapshot direct de Musa](https://mqhaji.github.io/renodx/renodx-rdr1.addon64), build du 27 décembre 2026, 2 060 288 octets, SHA-256 `1a773b4379194016dd57366e7f02fc34307263a55459a17d92c1c301284ea081` ; ses octets sont identiques à l'asset `snapshot` de `mqhaji/renodx`. L'URL reste mutable : tout changement d'octets est refusé. Les URL GitHub versionnées redirigent et ne sont donc pas utilisées par ce fetcher. RDR1 n'a pas été ajouté au catalogue de planification versionné : utiliser `profile preview --appid 2668510` ; `plan` peut encore rendre `api-unknown` et `no-catalog-renodx-snapshot`. Aucun input ni catalogue n'a été mis à jour.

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

## S07 — Inventaire et cycle des mises à jour

Même racine et même AppID que pour `profile preview`. Garder Steam, le jeu et les autres installateurs arrêtés pendant toute écriture.

```sh
dotnet run --project RHI.Linux.Cli -- profile inventory --steam-root "$STEAM_ROOT" --appid "$APP_ID" --json
dotnet run --project RHI.Linux.Cli -- profile update --steam-root "$STEAM_ROOT" --appid "$APP_ID" --confirm-offline --json
dotnet run --project RHI.Linux.Cli -- profile update-all --steam-root "$STEAM_ROOT" --confirm-offline --json
dotnet run --project RHI.Linux.Cli -- profile no-mods --steam-root "$STEAM_ROOT" --appid "$APP_ID" --confirm-offline --json
```

- **Inventaire** : lit uniquement le journal publié, sans créer d'état ni certifier l'état réel du disque. Les nouveaux journaux indiquent AppID, version ReShade, empreinte de l'installeur et empreintes des fichiers. Les journaux S06 restent lisibles ; seul un jeu d'empreintes approuvé permet de les reconnaître.
- **Update** : remplace explicitement les fichiers gérés par les artefacts approuvés dans cette version de RHI, à noms de cible identiques. Une réinstallation ordinaire conserve la version encore installée ; un résultat inchangé n'entraîne aucun téléchargement. Un changement inattendu des fichiers gérés entraîne un refus, et une erreur d'artefact ne déclenche pas de retrait préalable. Les INI utilisateur et les préfixes ne sont pas modifiés. Une interruption après publication du journal se reprend par `profile resume`, sans téléchargement. Aucun nouveau canal ni aucune nouvelle version officielle ne sont ajoutés par cette étape.
- **Update All** : traite les jeux épinglés détectés indépendamment, sans installer de profil absent ni réactiver un profil retiré. Le JSON donne un résultat ou une erreur par AppID ; les erreurs incluent les installations épinglées non résolues. Le code de sortie est `1` si au moins un jeu échoue, même si d'autres ont réussi. Ce n'est pas une transaction globale.
- **Sans mods gérés** : restaure uniquement ce que RHI possède. Le CLI ne lance rien et ne change pas les options Steam. Vérifier les mods tiers et rétablir les options Steam d'origine avant de lancer le jeu : ce résultat ne certifie pas un jeu vanilla.

Les mêmes actions sont disponibles dans le [parcours de bureau](DESKTOP.md#essayer-le-parcours-s07-sur-un-jeu). Le bureau et le CLI partagent l'inventaire et les règles de transaction.

### Initialiser les préférences ReShade

Après `profile install` et **avant le premier lancement**, Steam et le jeu étant arrêtés :

```sh
dotnet run --project RHI.Linux.Cli -- profile config-preview --steam-root "$STEAM_ROOT" \
  --appid "$APP_ID" --show-fps on --json
dotnet run --project RHI.Linux.Cli -- profile config-init --steam-root "$STEAM_ROOT" \
  --appid "$APP_ID" --show-fps on --review-token "$REVIEW_TOKEN" --confirm-offline --json
```

L'option `--overlay-key end|home|<1-254>` choisit explicitement la touche d'overlay (`End` = 35, `Home` = 36). RDR1 épingle **End** par défaut pour éviter le conflit avec l'overlay Rockstar : `config-preview` sans autre réglage produit déjà `[INPUT]\r\nKeyOverlay=35,0,0,0\r\n`, et le bureau présélectionne End. Les autres profils conservent le choix ReShade par défaut sauf sélection explicite. Le nouveau sélecteur graphique est compilé mais n'a pas encore été testé visuellement.

Lire d'abord l'INI proposé et reprendre son `reviewToken` à l'identique. On peut également préciser `--performance-mode on|off` et `--preset "Local preset.ini"` dans les **deux** commandes. Le preset doit déjà être à côté de l'exécutable, en UTF-8 et sans lien ; la validation reprend le détecteur WinUI partagé. RHI épingle ses octets pendant la revue mais ne le copie pas et ne fournit pas les shaders qu'il référence. Le jeton est lié à l'AppID, à l'installation, au préfixe, à la transaction et aux octets revus.

`config-init` crée uniquement un **nouveau** `ReShade.ini` et refuse tout INI ReShade existant, même avec une casse différente. Le fichier est une préférence utilisateur : ReShade peut le réécrire, et `remove` ou `no-mods` le laisse en place. Pour un essai réversible, relever l'absence initiale et, après le test, archiver l'INI créé uniquement s'il a bien été identifié comme appartenant à cet essai. Une nouvelle installation continuera à signaler une configuration existante. Les options Steam d'origine doivent être restaurées séparément.

Premier essai conseillé : **Kingdom Come: Deliverance II (1771300)** en solo/DX12, sans preset externe. Après accord, vérifier en lecture seule l'absence d'INI et de conflits, puis essayer `--show-fps on` pour observer un réglage visible. Relever le log de chargement, l'affichage FPS et le retour à l'état initial séparément ; cela ne valide ni les shaders ni le HDR.

## RDR1 — installation et chargement réels

Avec Steam et RDR1 fermés et après accord explicite, la transaction `0b57fe03092c44338e1685900d1bebc9` a installé `dxgi.dll` et `renodx-rdr1.addon64` dans le dossier Steam réel. Leurs tailles et SHA-256 ont été revérifiés. `config-init` a ensuite créé `ReShade.ini` en mode `0600`, avec exactement `[INPUT]\r\nKeyOverlay=35,0,0,0\r\n` (End), SHA-256 `bc64249a6feeecc19e2502642933f63fe594e38a1f5bee73cc69aa1868506eba`. Les empreintes de `RDR.exe`, `PlayRDR.exe`, `system.reg` et `localconfig.vdf` sont restées identiques. Les preuves sont dans `/tmp/rhi-rdr1-real-install-eSOxu6`.

L’option `WINEDLLOVERRIDES="dxgi=n,b" %command%` a ensuite été saisie manuellement et relue à l’identique. `profile launch --confirm-offline` a remis `steam://rungameid/2668510` (`handlerExited`) ; GE-Proton 11-20 a démarré `PlayRDR.exe` puis `RDR.exe`. La copie `ReShade.final.log` (SHA-256 `b0c97625b592005bb9c65016640183bdeee31002ec4be47f78185864e63657f7`) confirme ReShade `6.9.0.2243`, RenoDX `0.2026.1226.2334` et les périphériques/swapchains D3D12. Elle compte **0 erreur** et deux avertissements (comptage de référence initial, puis `DXGI_ERROR_INVALID_CALL` pendant un `ResizeBuffers`). **L’utilisateur confirme l’image correcte, le HDR actif et l’ouverture de RenoDX avec End.** La copie `ReShade.final.ini` (SHA-256 `4bbc81ae7414096963d4820535bec936bf665f223ccc5f5bc7bfb354c1878312`) conserve `KeyOverlay=35` et les réglages RenoDX réécrits pendant l’essai.

Les empreintes inchangées du paragraphe précédent valent pour l’installation **avant lancement** ; ensuite, Steam a enregistré l’option et Wine/ReShade ont mis à jour leurs fichiers runtime. Le profil est laissé installé à la demande de l’utilisateur. **Le rollback réel n’est pas testé.**

## Validation réelle

**Kingdom Come: Deliverance II — DX12/x64, GE-Proton11-18, RTX 5080 (pilote Linux 620.85.02).** ReShade `6.9.0.2243` s'est initialisé via `dxgi.dll` ; le log atteste le chargement de `renodx-kingdomcome2.addon64`, l'enregistrement de RenoDX `0.2026.1112.413` et des remplacements de pipelines D3D12. Après fermeture du jeu par l'utilisateur, l'option Steam temporaire a été retirée et les deux DLL désinstallées. La comparaison du dossier cible ne détecte aucun fichier initial perdu ou modifié ; seul `ReShade.log`, généré par l'essai, a été laissé comme preuve. Rendu et HDR non confirmés.

**Risk of Rain 2 — DX11/x64, GE-Proton 11-18, RTX 5080 (pilote 620.85.02).** Unity a créé un périphérique Direct3D 11 (feature level 11.1), et le journal montre ReShade `6.9.0.2243` et RenoDX Unity `0.2026.1210.26` chargés. L'écran est toutefois resté à 1 % avec le profil, tandis que le témoin sans mod en DX11 a atteint la cinématique. Les deux DLL ont été retirées et les options Steam remises à vide. Le jeu a généré des fichiers au lancement, et le témoin a régénéré `ConVarNames.txt` ; on ne les a pas écrasés ni effacés. Cette combinaison ne doit pas être présentée comme jouable : il reste à isoler ReShade de l'add-on ou à valider un autre jeu DX11.

Après accord sur les jeux, leurs chemins et les écritures, valider un jeu à la fois :

1. Noter jeu/AppID, Proton, GPU et options Steam d'origine. Relever l'état initial des fichiers du dossier cible et confirmer le mode solo et l'API prévue.
2. Installer, appliquer les options dans Steam avec accord, lancer via Steam. Conserver la preuve du chargement ReShade **et** de l'add-on RenoDX (log ou overlay). Noter séparément qualité de l'image et HDR ; ni le lancement ni le chargement ne prouvent le HDR.
3. Fermer le jeu, retirer le profil et restaurer exactement les options Steam d'origine. Comparer à l'état initial. ReShade et RenoDX peuvent créer INI, logs ou autres fichiers pendant le jeu : ils ne sont **pas** attribués à RHI, et leur retrait éventuel nécessite identification par rapport à l'état initial et accord distinct. Ne pas effacer de fichier préexistant.

`python3 tools/test-linux-profile-smoke.py` reproduit le téléchargement, l'installation, la réapplication, la configuration et le retrait des véritables artefacts sur des bibliothèques jetables, sans lancement. Utiliser `--appid 1771300` pour limiter à KCD II ou `--appid 2668510` pour RDR1. Pour RDR1, ce smoke test (y compris End par défaut et Home explicite) et `profile verify-assets --appid 2668510 --json` passent ; la revue préalable de l'installation réelle n'a signalé aucun blocage et a proposé `WINEDLLOVERRIDES="dxgi=n,b" %command%`, sans écriture à cette étape. Ce test réseau est volontairement hors CI : les tests CI compilent et extraient des fixtures locales sans dépendre de snapshots externes.
