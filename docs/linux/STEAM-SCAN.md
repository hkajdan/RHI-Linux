# S01 — Scanner Steam natif

- `RHI.Linux` (net10.0) contient l'adaptateur de lecture du disque et ses types de résultat. Il n'a aucune dépendance NuGet, WinUI ou Windows.
- `RHI.Linux.Cli` (net10.0) ne référence que l'adaptateur ; il valide les arguments et sérialise le résultat.
- `RHI.Linux.Tests` (net10.0, xUnit) teste l'adaptateur sur des répertoires temporaires. `tools/test-linux-scan.py` teste le vrai CLI, sans pointer vers Steam.

Le code upstream ne contient pas de lecteur textuel générique à extraire : `GameDetectionService.Steam.cs` découvre les bibliothèques par regex dans un service Windows (registre, normalisation des séparateurs), et `ExtractVdfValue` ne distingue pas les niveaux ni les documents mal formés. `SteamPlaytimeService` lit des champs propres à `localconfig.vdf` ; les lecteurs d'appinfo et de raccourcis lisent du KeyValues binaire. S01 ne change pas ces parcours Windows. Le nouveau lecteur couvre le sous-ensemble textuel utilisé ici (objets imbriqués, chaînes et commentaires `//`), pas les directives KeyValues.

## Utilisation

Depuis la racine du dépôt, dans `devenv shell` :

```sh
dotnet run --project RHI.Linux.Cli/RHI.Linux.Cli.csproj -- scan --steam-root "$HOME/.local/share/Steam" --json
```

Le scanner part du dossier `steamapps` sous la racine fournie. Il ajoute les bibliothèques absolues de `libraryfolders.vdf` (format moderne ou ancien) et lit leurs `appmanifest_*.acf`, sans lancer Steam. Un manifeste retenu doit déclarer le même AppID que son nom de fichier et un `installdir` simple. Un dossier de jeu absent reste visible avec `gameDirectoryExists: false`. Un AppID présent plusieurs fois garde une ligne par manifeste, avec `duplicateAppId: true`. La liste est triée par AppID puis par chemin ; la déduplication des bibliothèques est lexicale après normalisation, pas par résolution des alias et liens symboliques.

`games[].prefix` indique l'état des emplacements conventionnels `steamapps/compatdata/<AppID>/pfx` dans **toutes** les bibliothèques accessibles, y compris les bibliothèques externes. Ce n'est pas une preuve de l'utilisation du préfixe par Proton, ni une détection d'un jeu Windows plutôt que natif.

| État | Signification |
|---|---|
| `found` | Un seul dossier `pfx` observé, sans AppID dupliqué et sans bibliothèque inconnue ou indisponible. |
| `missing` | Aucun candidat aux emplacements conventionnels des bibliothèques connues ; leur découverte n'a pas signalé d'erreur. |
| `uncertain` | Candidat incomplet/inaccessible, ou liste des bibliothèques incomplète/indisponible. |
| `ambiguous` | Plusieurs candidats, ou un candidat pour plusieurs manifestes portant le même AppID. |

La sortie standard contient un objet JSON avec `games` et `diagnostics`. Le champ `games[].name` reprend le nom Steam lorsqu'il figure dans le manifeste (il peut être nul). Une liste VDF manquante ou invalide n'empêche pas de lire la bibliothèque principale, et un mauvais manifeste n'empêche pas de lire les autres. Code de sortie : `0` si le scan a pu lire le dossier `steamapps` principal, éventuellement avec diagnostics ; `1` si le scan ne peut pas commencer sur cette racine ; `2` pour des arguments invalides. Rien n'est écrit dans les bibliothèques ni les préfixes. Les horodatages d'accès peuvent être mis à jour par le système de fichiers.
