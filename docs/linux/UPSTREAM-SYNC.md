# S05 — Synchroniser le logiciel et le catalogue séparément

## Répétition locale

L'API des releases de RankFTW/RHI et les refs `RHI-*` confirmaient que **2.9.6.9** était la dernière stable. `upstream/main` (`a6292dc3`) contenait déjà un commit de release **2.9.6.10 Beta 7** (`277eb863`) : une beta n'est pas le second tag stable demandé. On a donc rejoué **2.9.6.8** (`7eb73436774fb3ea7c3636514bdc0ac429d7b60e`) → **2.9.6.9** (`658c4b1971d9c3850eb62b607d89951c69eb1c68`), sans publier ni réécrire `linux/main`.

Méthode : appliquer le diff complet S04 (.9 → fork) à .8, puis appliquer le vrai diff upstream .8 → .9 à ce portage simulé. Le worktree local est sur `test/s05-upstream-replay`, dont l'index porte le résultat (pas de commit). Pour reproduire dans un nouveau worktree avec un nom de branche libre :

```sh
set -eu
from=RHI-2.9.6.8
to=RHI-2.9.6.9
fork=d98ebed9
scratch=$(mktemp -d)
git diff --binary "$to" "$fork" > "$scratch/fork.patch"
git diff --binary "$from" "$to" > "$scratch/upstream.patch"
git worktree add -b test/s05-reproduction "$scratch/replay" "$from"
git -C "$scratch/replay" apply --3way "$scratch/fork.patch"
git -C "$scratch/replay" apply --3way "$scratch/upstream.patch"
git -C "$scratch/replay" diff --name-only --diff-filter=U
git -C "$scratch/replay" diff --cached --exit-code "$fork" --
```

Résultat : **0 conflit**, les 21 fichiers modifiés upstream sont repris et l'arbre final est identique à `d98ebed9` avant S05. Les validations S05 sont effectuées avec les changements de catalogue ajoutés à ce résultat.

| Module | Conflits / observations |
|---|---|
| Projet WinUI et build | Aucun. Les deux patches touchent le csproj, mais les numéros de version upstream et la référence à `RHI.Core` sont indépendants. |
| Services WinUI, RHI.Cli et tests Windows | Aucun. Adoption ASI/CET, contrôle FPS, localisation et tests CLI upstream restent intacts ; aucun de ces comportements n'est porté ici. |
| Modèles, manifeste et base PCGW | Aucun. Le manifeste upstream démasque CRCGI ; la base suit upstream. Le catalogue Linux n'est pas synchronisé par cette opération. |
| Lecture PE, règles graphiques, scanner, transactions, profils Linux | Aucun. Les changements upstream ne chevauchent pas le code partagé de décision ou les adaptateurs Linux. |

Propositions de petites PR upstream : (1) isoler modèles, lecture et normalisation du manifeste de l'HTTP et du cache WinUI ; (2) isoler la lecture PE et les règles d'alias/priorité des effets fichier et du cache graphique. Ces frontières existent côté fork et réduiraient le diff durablement ; ne pas remonter dans ces PR les contraintes propres au plan Linux. La répétition n'a exigé aucune copie de règle.

## Dernier snapshot valide

Le tag et le SHA logiciel décrivent la **base upstream du code**, pas un tag de release Linux. Le catalogue de plan est un artefact séparé dans `catalog/` : octets d'origine de `manifest.json`, commit upstream complet et SHA-256 dans `manifest.lock.json`. Le premier snapshot part du commit de données `815367ba8f480223196c52379b2ef3a16e377a6e`, postérieur au tag 2.9.6.9 mais antérieur au nettoyage du manifeste qui retire des entrées au profit d'autres règles upstream. Le diff retenu ajoute notamment une restriction par préfixe et des indications d'API et de compatibilité. On ne suppose pas que « disponible sur main » signifie compatible avec ce fork.

- `plan` ne contacte jamais le réseau. Il lit le dernier snapshot validé embarqué dans la version construite, vérifie son SHA-256, exige le format 2 et refuse un champ requis absent ou non pris en charge. Des champs facultatifs nouveaux sont acceptés. Une surcharge `--catalog <file>` est une lecture locale ponctuelle, sans commit de données revendiqué, et échoue plutôt que de retomber silencieusement sur le snapshot embarqué.
- `catalog verify --lock <fichier> --json` vérifie explicitement un candidat distant sur une URL HTTPS RankFTW/RHI formée à partir du commit complet, sans redirection ; il borne la taille du manifeste à 1 Mio et la requête à 30 s. SHA-256 et parseur strict sont les mêmes que pour le plan. Un succès ne modifie aucun fichier. Les pannes et rejets laissent le dernier snapshot valide en place ; il n'y a pas de cache réseau mutable ni de promotion automatique.
- Pour promouvoir un nouveau candidat, récupérer ses octets en répertoire temporaire, calculer `sha256sum`, préparer le verrou, puis exécuter `dotnet run --project RHI.Linux.Cli -- catalog verify --lock <fichier> --json` dans `devenv shell`. Relire le diff de données contre les règles réellement consommées (dont les restrictions retirées ou remplacées côté upstream). Une compatibilité de schéma ne garantit pas une compatibilité métier. Mettre à jour **ensemble** `catalog/manifest.json` et `catalog/manifest.lock.json` dans une PR, puis reconstruire et tester le plan hors ligne. Pour revenir en arrière, restaurer ensemble les deux fichiers de la dernière révision validée et reconstruire.
- Les plans exposent `softwareUpstreamTag`, `softwareUpstreamCommit`, `catalogCommit`, `catalogSha256` et `catalogVersion`. Le catalogue n'est pas une autorisation d'installer : le CLI `profile` garde ses artefacts épinglés et ses protections S04 ; WinUI garde son contrat réseau/cache historique.

Voir le [modèle de PR](../../.github/PULL_REQUEST_TEMPLATE/upstream-sync.md), la [matrice versionnée](PARITY.md) et les [résultats de validation](ROADMAP.md#passation).
