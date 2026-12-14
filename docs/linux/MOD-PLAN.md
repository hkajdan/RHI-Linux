# S02 — Prévisualiser un mod sous Steam natif

`RHI.Core` (net10.0, BCL uniquement) porte les modèles du manifeste upstream, ses règles de désérialisation et de normalisation, la lecture PE, les alias/priorités graphiques et le nommage ReShade. WinUI référence ce projet : `ManifestService` garde le téléchargement et le cache, `PeHeaderService` garde la recherche de fichiers et les logs, et `GraphicsApiDetector` garde le cache, les heuristiques Unity et les libellés de l'interface. `RHI.Linux` réutilise le cœur mais ne charge aucun de ces adaptateurs Windows. Les règles plus conservatrices de prévisualisation ne changent pas les décisions d'installation sur Windows.

Source de la fixture : `manifest.json` de RankFTW/RHI 2.9.6.9, commit `658c4b1971d9c3850eb62b607d89951c69eb1c68`, SHA-256 `7f05700950f75467ba94da315ef5c05d5399e9ff2c53ea2f3f9161bbe6a26615`. La CI Ubuntu exécute les tests de l'adaptateur ; les mêmes tests de catalogue et de PE (`SharedCoreTests.cs`) sont compilés dans les tests upstream Windows.

## Utilisation

Dans `devenv shell`, renseigner `APP_ID` avec l'identifiant du jeu, puis lancer :

```sh
dotnet run --project RHI.Linux.Cli -- plan \
  --steam-root "$HOME/.local/share/Steam" --appid "$APP_ID" --json
```

Le JSON donne les installations et les exécutables candidats du premier niveau. Relancer avec `--library <chemin>` si plusieurs installations existent ou que la découverte est incomplète, puis `--exe <chemin relatif au jeu ou absolu>` pour choisir un exécutable. Un exécutable en sous-dossier peut être désigné explicitement. Les liens sous la bibliothèque ne sont pas suivis dans ce parcours de planification.

- ReShade est le mod par défaut. La prévisualisation ne propose qu'un proxy local DX11/DX12, à côté de l'exécutable choisi. Un nom déjà occupé (sans distinction de casse) entraîne un refus, même si le fichier ressemble à ReShade.
- L'API est présumée à partir des imports PE, ou imposée par un override exact du catalogue. Si les indices manquent ou proposent plusieurs API, `--api DX11` / `--api DX12` permet un choix explicite compatible avec les indices disponibles. La provenance est incluse ; DXGI seul n'est pas une preuve de D3D12.
- `--mod renodx` ajoute au plan ReShade l'URL de snapshot RenoDX si un override HTTPS exact existe. Pas de rapprochement approximatif, de téléchargement, ni d'inférence des fichiers contenus dans le snapshot. Le plan ne prouve ni le chargement sous Proton, ni l'absence d'anti-cheat.
- Par défaut, `plan` utilise le [snapshot embarqué et verrouillé](UPSTREAM-SYNC.md#dernier-snapshot-valide). Le plan indique le tag et le commit de la base logicielle upstream, et le commit, le SHA-256 et la version du catalogue. On peut comparer un autre fichier avec `--catalog <fichier>` : son SHA-256 est calculé mais son commit n'est pas revendiqué. La version 2 est la seule interprétée ; les champs déclarés dans `requiredFields` doivent être présents et pris en charge. La lecture historique WinUI reste permissive.
- Code de sortie : `0` pour une proposition à relire, `3` pour un plan JSON refusé ou qui requiert un choix, `2` pour des arguments invalides, `1` pour un catalogue ou une racine inutilisable. Même avec un code `0`, le CLI ne crée ni dossier de jeu, ni cache, ni proxy, et ne lance rien.

## S08 — Revue OptiScaler (expérimentale, en lecture seule)

```sh
dotnet run --project RHI.Linux.Cli -- plan \
  --steam-root "$HOME/.local/share/Steam" --appid "$APP_ID" \
  --exe "$GAME_EXE" --mod optiscaler --json
```

La revue se limite à **DX12 x64** et propose uniquement le nom du proxy `dxgi.dll`, à côté de l’exécutable. Si DX12 est seulement déduit d’un import DXGI, vérifier le moteur actif avant de confirmer avec `--api DX12`. Le proxy déjà occupé (y compris un lien cassé ou un nom en majuscules) entraîne un refus. Un autre proxy connu, un ASI, un add-on ou un marqueur OptiScaler adjacent refuse la coexistence sans attribuer ni déplacer ces fichiers. Un marqueur anti-cheat connu dans le dossier du jeu ou de l’exécutable bloque aussi la revue : l’absence de marqueur ne démontre pas la compatibilité.

Ce plan ne sélectionne aucun artefact, n’installe rien, ne configure ni Steam ni Proton et ne confirme pas le chargement, l’upscaling ou la génération d’images. Il ne concerne pas la chaîne RDR2/Vulkan.

### Vérifier l’archive OptiScaler épinglée

Télécharger séparément l’[archive officielle v0.9.5](https://github.com/optiscaler/OptiScaler/releases/tag/v0.9.5), asset GitHub `756098611`, puis vérifier sa copie locale dans `devenv shell` (7-Zip requis) :

```sh
dotnet run --project RHI.Linux.Cli -- profile verify-optiscaler-assets \
  --archive "$OPTISCALER_ARCHIVE" --json
```

| Entrée | Taille (octets) | SHA-256 |
|---|---:|---|
| `Optiscaler_0.9.5-final.20261116.7z` | 70 418 897 | `77e3ed76bed04e1fb32bacb5a72799ff172f3da22ed5231c0cf3e84fe6761662` |
| `OptiScaler.dll` (PE x64) | 26 052 912 | `e2300905b2b7e6e14c8c4b02c0c555c4582fafc92a2e36e117ce027b7e259d59` |
| `OptiScaler.ini` (modèle fourni) | 47 713 | `4f3314dc1fc4ecad800b2ce99c2adf972eda3954504dc3a273487ddaab75924d` |

La vérification ne télécharge rien. Elle transmet à 7-Zip une copie temporaire des octets vérifiés, lit les deux membres exacts à la racine vers la mémoire et supprime la copie temporaire. Elle n’exécute pas les scripts de l’archive, n’extrait ni ne qualifie les autres DLL et ne touche ni au jeu, ni au préfixe, ni aux options de Steam. Les deux membres vérifiés ne constituent pas une recette d’installation complète. Le JSON indique `protonLoadingValidated: false`.

## Validation locale

```sh
dotnet build RHI.Linux.Cli/RHI.Linux.Cli.csproj --verbosity minimal
dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj --verbosity minimal
python3 tools/test-linux-scan.py
python3 tools/check-manifest.py
```
