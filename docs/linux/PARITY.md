# Matrice de parité Linux — révision S05

Référence logicielle : **RHI-2.9.6.9** (`658c4b1971d9c3850eb62b607d89951c69eb1c68`).
Catalogue de planification : [verrou versionné](../../catalog/manifest.lock.json), format 2.

Statuts : **partagé** = même implémentation ; **adapté et validé** = adaptation avec preuve dans le périmètre précisé ; **non testé** = pas de preuve suffisante (inclut le non porté) ; **non applicable** = hors cible Linux. Un test de fixture ne prouve pas une compatibilité jeu/Proton.

| Fonction | Statut | Preuve / limite |
|---|---|---|
| Modèles, normalisation du catalogue, lecture PE et règles graphiques communes | partagé | `RHI.Core` ; tests communs S02 Linux/Windows. Le gate strict de planification n'est pas appliqué au cache WinUI ; Windows S05 reste à vérifier. |
| Steam natif : scan, plan ReShade DX11/DX12 en lecture seule | adapté et validé | Fixtures externes, profils x86/x64 selon le PE, refus explicites ; ne prouve pas le chargement. |
| Snapshot de planification Linux, provenance et vérification de candidat | adapté et validé | Snapshot embarqué ; défaillances simulées, vérification distante explicite et aucun changement de fixture. Pas de changement du réseau/cache WinUI. |
| Transactions de fichiers et reprise | adapté et validé | Fixtures, panne et reprise en second processus ; pas de test de coupure électrique. |
| ReShade + RenoDX DX12 | adapté et validé | KCD II, GE-Proton11-18, RTX 5080 : installé, chargé et retiré ; qualité d'image et HDR **non testés**. |
| ReShade + RenoDX DX11 jouable | non testé | Risk of Rain 2 : chargé et retiré, mais chargement du jeu bloqué à 1 %. Suivi reporté ; aucun nouvel essai S05. |
| Flatpak, Avalonia, Heroic/Lutris, OptiScaler, Luma, DXVK, Vulkan, DLSS | non testé | Sessions ultérieures ; aucune parité déduite des preuves ReShade. |
| HDR de bout en bout | non testé | Le chargement et les événements de remplacement ne prouvent pas le signal. |
| WinUI sous Linux, Xbox/Game Pass local, NVAPI/DRS Windows, jeux Linux natifs | non applicable | Hors périmètre ; WinUI reste validé sur Windows. |
