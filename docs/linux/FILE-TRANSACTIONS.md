# S03 — Transactions sur fixtures

`FileTransactionStore` est le moteur du parcours Linux, validé ici sur fixtures. S03 n'exposait pas de commande d'écriture ; les profils explicites de S04 réutilisent désormais ce moteur. Le `plan` S02 reste une prévisualisation : il ne constitue pas un plan de transaction et n'autorise aucune écriture. L'entrée S03 est un `FileTransactionPlan` explicite avec racine d'installation existante, préfixe existant facultatif et liste de fichiers préparés. Le préfixe sert uniquement d'identité de verrouillage ; S03 n'y écrit pas.

## Propriété et sauvegardes

- Un fichier absent peut être créé. Un fichier existant est étranger par défaut, même si ses octets sont déjà ceux du mod. Seule une empreinte SHA-256 d'origine explicitement approuvée autorise son remplacement. Deux noms qui ne diffèrent que par la casse sont refusés.
- Les chemins cibles sont des noms simples à la racine d'installation. Le moteur ouvre les répertoires sans suivre les liens, utilise des descripteurs pour les écritures et refuse notamment liens symboliques, fichiers spéciaux et fichiers à liens physiques multiples.
- Un inventaire par installation conserve l'état, les empreintes, les tailles et les modes Unix. Les contenus et sauvegardes du journal v2 sont des fichiers binaires privés en lecture seule, dédupliqués par SHA-256. Ils sont écrits et synchronisés avant de publier le journal. Le lecteur accepte toujours les journaux v1, dont les octets étaient inclus dans le JSON. La désinstallation se fonde sur cet inventaire, pas sur le type du mod. Un changement externe ou une sauvegarde absente/corrompue entraîne un refus, sans effacer le journal. Une réapplication identique vérifie l'inventaire et ne réécrit rien.
- L'état privé est sous `$XDG_STATE_HOME/rhi/transactions-v1` (par défaut `~/.local/state/rhi/transactions-v1`). Les tests injectent un emplacement temporaire. Des verrous `flock`, par périphérique et inode et acquis dans un ordre stable, sérialisent les processus RHI qui partagent ce répertoire d'état et une installation ou un préfixe. Les fichiers de verrou ne sont pas supprimés au relâchement.

## Journal et reprise

`Applying → Installed → Restoring → Removed`. Le moteur écrit et synchronise le journal avant de toucher un fichier, puis confirme l'étape après la publication. Le contenu est copié en flux et son empreinte est revérifiée avant publication. La copie se fait dans un inode temporaire sans nom (`O_TMPFILE`) ; un arrêt pendant la copie ne publie pas d'octets partiels. Le fichier complet est lié sans écrasement ou renommé atomiquement à la place du fichier autorisé. Le journal est lui-même remplacé atomiquement. Si un journal complet a été lié mais pas renommé, la reprise vérifie qu'il est le successeur de l'état publié avant de le promouvoir.

`Resume(scope)` n'a pas besoin du plan ni des fichiers d'origine : tout est conservé dans le journal. Seule l'étape marquée en cours accepte l'état avant **ou** après publication. Les autres étapes doivent correspondre exactement à l'état attendu. `Remove(scope)` restaure en ordre inverse. Après une application interrompue, reprendre d'abord l'application avant de demander la restauration ; aucune commande de forçage n'est fournie. Un journal incohérent n'est ni remplacé ni effacé.

## Mise à jour S07

`Installed → Updating → Installed`. Sous les mêmes verrous, le moteur confirme l'identifiant du journal et les empreintes des fichiers actifs et des sauvegardes. Il publie la prochaine révision avec un nouvel identifiant, les images de départ observables et les nouveaux contenus déjà vérifiés. Les sauvegardes d'avant la première installation restent la cible de la restauration ; les fichiers inchangés ne sont pas réécrits. Après interruption, reprendre l'update avant de restaurer. Les anciens journaux sont lisibles ; un ancien binaire ne doit pas être utilisé pour reprendre ou retirer un profil écrit dans le nouveau format étendu.

L'update de ce lot ne change pas l'ensemble des noms cibles. Les images actives de départ d'un update sont comptées en plus dans l'état transitoire, avec une borne totale de 768 Mio ; l'état installé reste borné à 384 Mio. Les fichiers d'un autre jeu ne sont pas affectés par le retrait, même quand les blobs privés sont dédupliqués.

## Inscription Vulkan dans un préfixe Wine (S08, interne)

Une transaction Vulkan ajoute une étape dans le même journal : elle écrit d'abord les fichiers du jeu et inscrit ensuite **une valeur DWORD** dans `system.reg`, à la clé Windows `HKLM\Software\Khronos\Vulkan\ImplicitLayers`. La valeur est le chemin Wine du nouveau manifeste `RHI-ReShade64.json`, qui requiert l'activation explicite du processus. Le retrait fait l'inverse : désinscrire la couche avant de retirer les DLL. La reprise utilise les verrous et le même journal pour les deux répertoires ; elle ne confond pas une valeur modifiée ou préexistante avec une valeur possédée. Une seconde inscription RHI dans le même préfixe est refusée.

Le moteur ne restaure **pas** une ancienne copie complète de `system.reg`. Il vérifie et édite seulement cette valeur d'une ruche hors ligne Wine v2 x64 ; il conserve une écriture étrangère faite pendant le jeu et peut restaurer les octets d'origine si la clé créée n'a pas été modifiée. La publication du fichier reste atomique et conditionnée à son empreinte courante. Une reprise avec un fichier de staging qui n'est plus conforme s'arrête et conserve le journal. Préfixes et installation distincts, mappage `Z:\ → /` vérifié pour l'inscription, liens et formats ambigus refusés. Aucun changement de canal Vulkan en place : retirer avant de réinstaller.

Cette voie est encore interne et validée sur fixtures. Le verrou RHI n'arrête **ni Wine ni Steam** et ne remplace pas un contrôle préalable du profil et de la bibliothèque. Elle ne modifie ni les options de lancement ni les couches Vulkan de l'hôte.

## Limites testées et non testées

- Linux x64, procfs et système de fichiers acceptant `O_TMPFILE`, les liens et la synchronisation des répertoires. Validé sur Btrfs et tmpfs avec des fixtures ; les coupures d'alimentation et les autres systèmes de fichiers ne sont pas testés.
- Au plus 32 fichiers, 192 Mio par image et 384 Mio au total pour le contenu à installer et les sauvegardes v2. Le stockage privé garde les images y compris après restauration réussie ; il n'y a pas de purge automatique. Les gros fichiers ne sont pas sérialisés en base64 dans le journal. Pas de sous-répertoire à créer, ni de prise en charge des ACL, des attributs étendus ou de la restauration des dates.
- L'opération doit avoir lieu jeu, Steam et autres installateurs arrêtés. Les empreintes sont revérifiées avant publication et en fin d'opération ; les verrous ne protègent pas contre un autre programme qui écrit en même temps ou renomme une racine hors du protocole.

Tests : `dotnet test RHI.Linux.Tests/RHI.Linux.Tests.csproj` dans `devenv shell`. L'exécutable de test se relance dans un second processus sur un répertoire temporaire marqué. Les tests l'arrêtent de force pendant la copie, entre la liaison et le renommage, et entre deux étapes. Aucun jeu ni préfixe utilisateur n'est utilisé.
