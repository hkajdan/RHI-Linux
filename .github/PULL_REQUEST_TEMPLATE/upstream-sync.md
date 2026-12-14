## Source logicielle

- Tag stable précédent → nouveau tag (ou transition historique) :
- Commits upstream complets / base fork / branche de répétition :
- Résolution par module et diff spécifique au fork :
- Règles partagées modifiées ou extraction upstream proposée :

## Catalogue (indépendant du tag)

- Commit de données / SHA-256 / version :
- Diff métier relu, dont restrictions retirées ou remplacées côté upstream :
- Dernier snapshot valide conservé en cas de rejet ; éventuel retour arrière (octets + verrou) :

## Validation et limites

- Linux : build CLI, tests, fixture en lecture seule et provenance du plan :
- Windows : build WinUI et RHI.Cli, tests upstream et partagés (lien ou « non testé ») :
- Panne réseau, JSON invalide, champ requis incompatible, empreinte erronée :
- [Matrice de parité](../../docs/linux/PARITY.md) et [passation](../../docs/linux/ROADMAP.md) à jour :
- Aucune publication automatique ni essai sur bibliothèque Steam réelle :
