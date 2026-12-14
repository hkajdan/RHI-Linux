# RHI Linux fork

- Lire `docs/linux/ROADMAP.md` et exécuter uniquement la session demandée. La prochaine est **S01** ; ne pas lancer les suivantes automatiquement.
- Utiliser `devenv shell` (.NET 10). Le projet WinUI upstream se construit sur Windows ; ne pas contourner ses contraintes pour le faire passer dans la CI Linux.
- Garder l'historique et les noms upstream autant que possible. Extraire les règles partageables plutôt que les dupliquer ; réserver les adaptateurs aux effets système. Ne pas reformater ou déplacer des fichiers sans rapport.
- En développement, utiliser des fixtures et des répertoires temporaires. Pas d'écriture dans une bibliothèque Steam réelle, un préfixe utilisateur ou des options de lancement sans accord explicite. Aucun contournement d'anti-cheat.
- Avant de rendre la main : mettre à jour le statut dans la roadmap et noter les fichiers, les commandes réellement exécutées, leur résultat et les validations restantes. Aucun commit, push ni release sans demande explicite.
