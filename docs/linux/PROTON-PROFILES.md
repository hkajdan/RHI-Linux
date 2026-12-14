# S04 — ReShade + RenoDX pour Steam/Proton

Profils expérimentaux, uniquement en solo, sans anti-cheat actif. **Validés sur fixtures, pas encore sous Proton sur un jeu réel.** Rien ne modifie les options Steam ou un préfixe automatiquement.

| Jeu (AppID) | Profil | Exécutable attendu | Fichiers placés à côté |
|---|---|---|---|
| Far Cry 3 (220240) | DX11, x86, campagne solo | `bin/farcry3_d3d11.exe` | `dxgi.dll`, `renodx-duniaengine.addon32` |
| Final Fantasy VII Remake Intergrade (1462040) | DX12, x64, solo | `End/Binaries/Win64/ff7remake_.exe` | `dxgi.dll`, `renodx-ff7remake.addon64` |
| Kingdom Come: Deliverance II (1771300) | DX12, x64, solo | `Bin/Win64MasterMasterSteamPGO/KingdomCome.exe` | `dxgi.dll`, `renodx-kingdomcome2.addon64` |

L'exécutable et son type PE sont contrôlés, mais la configuration du jeu doit sélectionner l'API du tableau. Par exemple, le profil Far Cry 3 ne choisit pas le rendu DX11 à la place du jeu/launcher, et le profil FFVII ne doit pas être utilisé avec `-dx11`. Les marqueurs anti-cheat reconnus dans les répertoires inspectés bloquent le profil ; leur absence ne prouve pas l'absence d'anti-cheat. Ne pas désactiver ou contourner une protection.

## Provenance

- [ReShade 6.9.0, full add-on support](https://reshade.me/downloads/ReShade_Setup_6.9.0_Addon.exe) : installeur NSIS extrait par 7-Zip sous Linux, **jamais exécuté**. Seul le membre exact à la racine est extrait sur stdout, avec limite de taille. Aucun shader tiers installé.
- [Wiki officiel RenoDX](https://github.com/clshortfuse/renodx/wiki/Mods) : les liens de ces entrées redirigeaient de `clshortfuse.github.io/renodx` vers `renodx.com`. Le code épingle les URL HTTPS finales des [add-ons Far Cry 3](https://renodx.com/renodx-duniaengine.addon32) [FFVII](https://renodx.com/renodx-ff7remake.addon64) et [KCD II](https://renodx.com/renodx-kingdomcome2.addon64), et refuse les redirections.
- Tailles et SHA-256 de l'installeur, des deux DLL ReShade et des add-ons sont dans `RHI.Linux/Profiles/ProfileCatalog.cs`. Empreintes relevées au téléchargement HTTPS, pas signatures éditeur. Les snapshots sont mutables côté serveur : un changement d'octets entraîne un refus, pas une mise à jour automatique. Aucun binaire tiers ne figure dans Git.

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

Le préfixe Proton doit déjà exister, initialisé en lançant le jeu **sans mod**, et l'installation ne doit pas être ambiguë. La prévisualisation présente les destinations, les conflits et une proposition d'options. Elle préserve les arguments compatibles ; les wrappers complexes, options avec opérateurs shell et overrides existants non équivalents restent à arbitrer manuellement. Aucun accès à `localconfig.vdf`.

- `profile install` : mêmes arguments que `preview`, plus `--confirm-offline`, une fois le jeu et Steam arrêtés. Télécharge, vérifie et installe uniquement via la transaction S03. Un proxy/add-on existant ou une configuration ReShade existante peut bloquer le parcours ; aucun fichier étranger n'est écrasé.
- `profile launch` : mêmes arguments et confirmation, avec la valeur effectivement appliquée **manuellement dans Steam** passée à `--steam-options`. Vérifie l'inventaire et ouvre `steam://rungameid/<AppID>`, sans appeler Wine ni la DLL directement. La chaîne donnée par l'utilisateur n'est pas relue depuis Steam. Le succès de la commande confirme seulement la remise de l'URI au gestionnaire.
- `profile resume` ou `profile remove` : mêmes racine, AppID et `--json`, sans `--steam-options`. `resume` nécessite aussi `--confirm-offline`. `remove` retire uniquement les deux fichiers possédés et vérifiés par la transaction, sans téléchargement. Conserver le préfixe identifié et la sauvegarde jusqu'à la fin de la restauration.

Codes de sortie : `0` succès, `1` erreur d'artefact/système, `2` arguments invalides, `3` refus de transaction ou de profil. `scan` et `plan` restent en lecture seule.

## Validation réelle restant à faire

Après accord sur les jeux, leurs chemins et les écritures, valider un jeu à la fois :

1. Noter jeu/AppID, Proton, GPU et options Steam d'origine. Relever l'état initial des fichiers du dossier cible et confirmer le mode solo et l'API prévue.
2. Installer, appliquer les options dans Steam avec accord, lancer via Steam. Conserver la preuve du chargement ReShade **et** de l'add-on RenoDX (log ou overlay). Noter séparément qualité de l'image et HDR ; ni le lancement ni le chargement ne prouvent le HDR.
3. Fermer le jeu, retirer le profil et restaurer exactement les options Steam d'origine. Comparer à l'état initial. ReShade et RenoDX peuvent créer INI, logs ou autres fichiers pendant le jeu : ils ne sont **pas** attribués à RHI, et leur retrait éventuel nécessite identification par rapport à l'état initial et accord distinct. Ne pas effacer de fichier préexistant.

`python3 tools/test-linux-profile-smoke.py` reproduit le téléchargement, l'installation, la réapplication et le retrait des véritables artefacts sur des bibliothèques jetables, sans lancement. Ce test réseau est volontairement hors CI : les tests CI compilent et extraient des fixtures locales sans dépendre de snapshots externes.
