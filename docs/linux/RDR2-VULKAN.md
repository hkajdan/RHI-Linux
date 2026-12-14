# S08 — RDR2/Vulkan : vérification et sonde

**Profil expérimental : installation et chargement confirmés dans RDR2, rendu et HDR confirmés par l’utilisateur ; retrait réel à tester.** La revue, l'installation, la configuration, le lancement simulé et le retrait ont été prouvés sur des fixtures Proton. RHI bloque l'installation en présence de proxys, d'ASI ou d'add-ons étrangers dont la coexistence n'a pas été validée. RDR2 AppID `1174180` utilise une chaîne Vulkan différente du proxy DXGI de KCD II. Le [guide RenoDX](https://github.com/clshortfuse/renodx/discussions/630) exige Vulkan (DX12 non pris en charge), une nightly ReShade avec add-ons et un add-on spécifique. Il recommande **End** pour éviter le conflit de **Home** avec Rockstar. Ses instructions de rendu HDR sous Windows ne constituent pas une validation HDR sous Linux.

## Artefacts épinglés

| Entrée | Provenance | Taille / SHA-256 de l'entrée |
|---|---|---|
| Archive ReShade x64 | [run 49179331790](https://github.com/crosire/reshade/actions/runs/49179331790), commit `dc744a0c73d8a0b98e99e88199b9b341f0830833`, artefact `16703218709` | 2 519 870 / `61b9abc81ddfa8381df13264531f06c1c052067936cd9cbec464f85c30becbf7` |
| Archive du chargeur Windows x64 | [index officiel LunarG](https://vulkan.lunarg.com/sdk/files.json), `VulkanRT-X64-1.4.350.0-Components.zip` | 20 034 700 / `23ce69f32cef3e2799617e2b1776cd0c71030d23a91f8375821cc40d76b185b9` |
| Snapshot RenoDX RDR2 | [release de l'auteur](https://github.com/mqhaji/renodx/releases/tag/snapshot), asset `820631308` | 4 923 904 / `389f61de0bb1f8c7d2dfba981968a96706a8b6714ef308f31c35623619d789f3` |

Le CLI vérifie des copies locales, sans lancement ni changement de Steam. Il vérifie les archives avant d'en extraire **en mémoire** les seuls membres attendus, avec confirmation des tailles, SHA-256 et du format DLL PE x64. Ne pas remplacer un artefact épinglé par le « dernier » si le snapshot évolue ou si la nightly expire. La commande distingue `experimentalProfileAvailable: true` de `rdr2GameValidated: false`.

```sh
devenv shell -- dotnet run --project RHI.Linux.Cli -- profile verify-vulkan-assets \
  --reshade-zip "$RESHADE_ZIP" --loader-zip "$LOADER_ZIP" --renodx-addon "$RENODX_ADDON" --json
```

## Parcours expérimental dans le bureau

1. Lancer `devenv shell -- dotnet run --project RHI.Linux.Desktop`. Sélectionner RDR2 → **ReShade** → **Review installation**, en partant des options Steam réelles (champ vide si elles sont absentes).
2. Sur un profil **sans conflit**, fournir l'archive [nightly épinglée](https://nightly.link/crosire/reshade/actions/runs/49179331790/ReShade%20(64-bit).zip), l'archive [LunarG épinglée](https://vulkan.lunarg.com/sdk/download/1.4.350.0/windows/VulkanRT-X64-1.4.350.0-Components.zip) et le [snapshot RenoDX](https://github.com/mqhaji/renodx/releases/download/snapshot/renodx-rdr2vk.addon64). RHI vérifie la revue et les octets avant d'écrire. Fermer Steam et le jeu avant de confirmer l'installation.
3. **Configure ReShade → Create ReShade.ini** initialise la touche **End**. L'INI ne remplace jamais un fichier existant. Configurer les options proposées dans Steam, puis les recopier dans RHI pour **Launch**. RHI ne réécrit pas les options Steam.
4. **Remove managed mods** retire uniquement les fichiers gérés et l'entrée du registre du préfixe. Rétablir séparément les options Steam d'origine. Le fichier `ReShade.ini` et les fichiers tiers sont conservés.

Le CLI donne les mêmes actions avec `profile vulkan-preview|vulkan-install|vulkan-config-init|vulkan-launch|vulkan-resume|vulkan-remove|vulkan-inventory`. Exécuter `RHI.Linux.Cli` sans argument pour la syntaxe. Le jeton de revue lie les chemins, l'identité de l'installation et du préfixe, et les options proposées.

**Coexistence ASI expérimentale :** le refus reste le défaut. Pour conserver un chargeur `dinput8.dll` déjà activé, le CLI accepte `--keep-asi-from <répertoire source approuvé>` pendant la revue et l'installation. Il vérifie et mémorise les empreintes des DLL/ASI x64 et leurs éventuels liens directs vers ce répertoire, sans les modifier. La proposition conserve `dinput8=n,b` et ajoute `vulkan-1=n` au même override ; RHI ne réécrit pas les options Steam. Si un lien ou une cible change, la vérification avant lancement échoue. Le chargement simultané est validé sur fixture et observé pour une installation réelle (voir ci-dessous). Cela ne garantit pas la compatibilité avec d'autres ASI. Réserver ce profil au mode Histoire ; pour le retour arrière, fermer le jeu et Steam, retirer le profil RHI, puis restaurer les options d'origine.

## Essai réel : niveaux de preuve

| Niveau | Résultat pour GE-Proton 11-18, RTX 5080 (pilote 620.85) |
|---|---|
| Installé | Les quatre empreintes gérées et l'entrée du registre Wine ont été vérifiées après le lancement. Les cinq liens ASI/proxy et les octets de leurs cibles sont inchangés. |
| Chargé | `ReShade.log` confirme ReShade `6.8.0.2` et RenoDX `0.2026.1202.331` dans `RDR2.exe` ; les logs ScriptHookRDR2 et VFS attestent l'activité des ASI au même lancement. |
| Image correcte | Confirmée visuellement par l’utilisateur. L’ouverture de l’overlay avec End n’est pas confirmée. |
| HDR confirmé | Confirmé par l’utilisateur sur cette installation. Le log atteste séparément une swapchain Vulkan 3840×2160 et un runtime `hdr10_st2084`. |
| Retrait | Testé sur fixtures ; à tester sur l’installation réelle. Profil laissé installé à la demande de l’utilisateur. |

## Preuve sur fixture

`tools/fixtures/vulkan-probe.c` est une sonde PE Windows qui crée une instance, une surface et une swapchain sans présenter d'image. Compiler avec MinGW x64 et les en-têtes Khronos, et lancer l'essai réseau **en amont** en récupérant les trois fichiers des sources indiquées. La sonde elle-même n'a pas besoin du réseau. Les commandes suivantes s'exécutent depuis la racine :

```sh
"$MINGW_CC" -std=c17 -O2 -I "$VULKAN_HEADERS/include" -static \
  tools/fixtures/vulkan-probe.c -o "$WORK/rhi-vulkan-probe.exe"

devenv shell -- python3 tools/test-linux-vulkan-probe.py \
  --probe "$WORK/rhi-vulkan-probe.exe" --wine-bin "$WINE_BIN" --xvfb "$XVFB" --icd "$LAVAPIPE_ICD" \
  --reshade-zip "$RESHADE_ZIP" --loader-zip "$LOADER_ZIP" --renodx-addon "$RENODX_ADDON"
```

Pour Wine, utiliser le répertoire `bin` du runner (avec `wine` et `wineserver`), un Xvfb et le JSON ICD **lavapipe** de l'hôte. Pour Proton, remplacer `--wine-bin "$WINE_BIN"` par `--proton-dir "$PROTON_DIR"` et, sur NixOS, lancer `devenv shell -- steam-run python3 …`. Le script copie alors la distribution Proton et fait initialiser un nouveau préfixe complet par son lanceur (`getcompatpath`, puis `runinprefix`), avec un dossier client Steam vide. Si le bac à sable ne voit pas un chemin sous le `/tmp` hôte, placer les entrées dans un répertoire temporaire accessible sous le cache utilisateur.

Le script isole le HOME et vérifie trois chemins : sans activation (aucun chargement), avec activation **du processus** (runtime ReShade et RenoDX enregistrés), et après suppression de l'enregistrement du préfixe jetable (aucun chargement, même avec activation demandée). Il fixe `RESHADE_DISABLE_GRAPHICS_HOOK=1` pour ce scénario Vulkan : cela coupe les hooks automatiques DirectX/OpenGL de [la nightly épinglée](https://github.com/crosire/reshade/blob/dc744a0c73d8a0b98e99e88199b9b341f0830833/source/dll_main.cpp), et non les points d'entrée exportés de la [couche Vulkan](https://github.com/crosire/reshade/blob/dc744a0c73d8a0b98e99e88199b9b341f0830833/source/vulkan/vulkan.cpp). Sans ce réglage, la sonde Proton préparée a bouclé entre `wglCreateContext` et `wglCreateLayerContext` après un premier enregistrement de RenoDX. Le réglage et l'activation n'existent que dans le processus de la sonde. La couche Windows n'est jamais enregistrée auprès du chargeur Vulkan de l'hôte.

| Runner de la sonde | Résultat |
|---|---|
| Wine Staging 11.21 + chargeur officiel LunarG 1.4.350.0 + Xvfb/lavapipe | Succès : runtime ReShade `6.8.0.2`, RenoDX `0.2026.1202.331`, création de swapchain et témoin de retrait. |
| Wine Staging 11.21 + chargeur Khronos compilé avec MinGW | Témoin exploratoire positif, **non retenu** : la compilation avertit que certains points d'entrée d'extensions ne sont pas pris en charge sans assembleur. |
| Binaires Wine de GE-Proton 11-18 et Proton 11.0-3 lancés seuls | Contrôles négatifs : échec avant activation. Les symboles LunarG situent la violation d'accès dans `windows_get_registry_files` au moment de l'appel à `CreateDXGIFactory1`. Le préfixe complet préparé par Proton évite ce défaut. |
| Lanceurs complets Valve Proton 11.0-3 et GE-Proton 11-18 + chargeur officiel + Xvfb/lavapipe | Succès dans les deux copies isolées : swapchain, RenoDX chargé uniquement avec activation et absent après retrait. Le client Steam n'a pas été utilisé. |
| `VK_ADD_IMPLICIT_LAYER_PATH` seul sur le préfixe Proton préparé | Couche non énumérée, aucun `ReShade.log` ; pas d'alternative au registre validée sur ce scénario. |

## Installation et retrait transactionnels sur fixture

Le backend interne prépare les trois DLL vérifiées et un manifeste `RHI-ReShade64.json` dérivé du modèle WinUI. Ce manifeste pointe vers la DLL adjacente et exige `RHI_VULKAN_RDR2=1`. Une seule transaction écrit d'abord les quatre fichiers puis inscrit la valeur du manifeste dans `system.reg` du préfixe ; elle désinscrit d'abord la couche au retrait. Elle ne s'approprie ni `ReShade.ini`, ni `ReShade.log`, ni `dinput8.dll`. Voir [les règles du journal](FILE-TRANSACTIONS.md#inscription-vulkan-dans-un-préfixe-wine-s08-interne).

Sur une fixture Wine Staging 11.21, le moteur a installé les **vrais artefacts épinglés** et Wine a lu la valeur du registre. La sonde a créé sa swapchain et chargé ReShade/RenoDX seulement avec l'activation, puis RHI a supprimé les quatre fichiers gérés et sa valeur. L'exécutable de sonde, le marqueur de DLL étrangère, l'INI, le journal et une valeur étrangère ajoutée par Wine sont restés intacts au retrait. Les arrêts forcés avant et après publication du registre sont également testés. Ce test ne charge pas les ASI de RDR2.

L'option `--managed` du script de sonde réutilise le CLI de RHI sur une fixture Steam et un faux gestionnaire d'URI. Le parcours complet (conflit ASI refusé sans écriture, revue, installation, INI, remise de l'URI, chargement de la sonde, retrait) passe sous Proton 11.0-3 et GE‑Proton 11‑18. Avec `--asi-fixture-dll <DLL compilée depuis tools/fixtures/asi-probe.c>`, le test vérifie aussi le chargement des deux modules factices et que le retrait préserve leurs liens et leurs octets. La variante passe sur GE-Proton 11-18 et sur la distribution Steam Proton 11.0. Aucun autre profil S08 n'est déduit de cette preuve.
