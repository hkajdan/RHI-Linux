# Matrice de parité Linux — révision S07 (partielle)

Référence logicielle : **RHI-2.9.6.9** (`658c4b1971d9c3850eb62b607d89951c69eb1c68`).
Catalogue de planification : [verrou versionné](../../catalog/manifest.lock.json), format 2.

Statuts : **partagé** = même implémentation ; **adapté et validé** = adaptation avec preuve dans le périmètre précisé ; **non testé** = pas de preuve suffisante (inclut le non porté) ; **non applicable** = hors cible Linux. Un test de fixture ne prouve pas une compatibilité jeu/Proton.

| Fonction | Statut | Preuve / limite |
|---|---|---|
| Modèles, normalisation du catalogue, lecture PE et règles graphiques communes | partagé | `RHI.Core` ; tests communs S02 Linux/Windows. Le gate strict de planification n'est pas appliqué au cache WinUI ; CI Windows S05 verte. |
| Steam natif : scan, plan ReShade DX11/DX12 en lecture seule | adapté et validé | Fixtures externes, profils x86/x64 selon le PE, refus explicites ; ne prouve pas le chargement. |
| Snapshot de planification Linux, provenance et vérification de candidat | adapté et validé | Snapshot embarqué ; défaillances simulées, vérification distante explicite et aucun changement de fixture. Pas de changement du réseau/cache WinUI. |
| Transactions de fichiers et reprise | adapté et validé | Fixtures, panne et reprise en second processus ; pas de test de coupure électrique. |
| ReShade + RenoDX DX12 | adapté et validé | KCD II, GE-Proton11-18, RTX 5080 : installé, chargé et retiré ; qualité d'image et HDR **non testés**. |
| ReShade + RenoDX DX11 jouable | non testé | Risk of Rain 2 : chargé et retiré, mais chargement du jeu bloqué à 1 %. Suivi reporté ; aucun nouvel essai S05. |
| Bureau Avalonia et paquet x64 | adapté et validé | Installation/restauration comparées au CLI sur une fixture DX12 ; démarrage hors SDK sur NixOS et Debian 12/Xvfb. |
| Interface upstream : Classic+, Tabs et Spotlight | adapté et validé | Sections repliables, onglets et cartes, ou bannière/carrousel et panneau latéral. Navigation, sélection, préférence et actions S06 sur une fixture commune sous Debian 12/Xvfb. |
| Lancement Steam du profil depuis le bureau | adapté et validé | Fichiers et options revérifiés ; remise de l'URI au gestionnaire factice. Le lancement réel n'est pas prouvé par S06. |
| Fonctions WinUI au-delà de S06 (collections, réglages des composants, contrôleurs, illustrations personnalisées) | non testé | Les trois dispositions ne promettent pas ces comportements ; aucune parité déduite des contrôles visibles. |
| Inventaire et mise à jour des profils épinglés | adapté et validé | CLI et bureau sur fixtures : mise à jour à noms identiques, reprise, Update All par jeu, retrait des seuls fichiers gérés. Aucune nouvelle version officielle installée. |
| Preset local et initialisation INI ReShade | adapté et validé | CLI et bureau sur fixture KCD II, avec les DLL officielles : sélection du preset, performance/FPS configurables, création sans écrasement et préférences conservées au retrait. Sur KCD II en DX12, compteur FPS affiché et overlay ouvert avec Home ; rendu du preset et retour arrière de cet essai non vérifiés. |
| Canaux ReShade, import de shaders/add-ons et édition d'un INI existant | non testé | Non portés. |
| Découverte Steam Flatpak et diagnostic de volume | adapté et validé | Fixtures natives/Flatpak, accès hôte et sandbox séparés (réponses simulées) ; client Steam Flatpak réel **non testé**. |
| Deck Desktop Mode / Game Mode | non testé | Aucun Deck utilisé. |
| RDR2/Vulkan : parcours expérimental | adapté et validé pour le chargement | Revue et transaction sur fixtures CLI/bureau ; ReShade, RenoDX et ASI chargés dans RDR2 sous GE-Proton 11-18 (RTX 5080). Rendu et HDR confirmés par l’utilisateur sur cette installation. Retrait vérifié sur fixtures uniquement ; retour arrière réel à tester. |
| RDR1/DX12 : profil ReShade + RenoDX épinglé | adapté et validé pour l’installation et le chargement | Artefacts officiels vérifiés, 139/139 tests sur l’isolat et 145/145 dans le checkout principal, installation/réapplication/configuration/retrait sur bibliothèque jetable. Transaction réelle `0b57fe03092c44338e1685900d1bebc9`, ReShade 6.9.0.2243 et RenoDX 0.2026.1226.2334 chargés en D3D12 sous GE-Proton 11-20. **Image correcte, HDR actif et overlay End confirmés par l’utilisateur.** Rollback réel et parcours graphique du sélecteur **non testés**. |
| OptiScaler : revue du proxy DX12 x64 et qualification des entrées | adapté et validé pour la revue et les empreintes | CLI en lecture seule : cible, collisions et refus sur fixtures ; archive officielle v0.9.5, DLL x64 et modèle INI vérifiés. Installation, chargement, upscaling et génération d’images non testés. Voir [MOD-PLAN.md](MOD-PLAN.md#s08--revue-optiscaler-expérimentale-en-lecture-seule). |
| Heroic/Lutris, Luma, DXVK, DLSS | non testé | Sessions ultérieures ; aucune parité déduite des preuves ReShade. |
| HDR de bout en bout | partiel | RDR2/Vulkan et RDR1/DX12 : HDR actif confirmé par l’utilisateur sur ses installations. Pas de matrice systématique session/GPU/écran ; le chargement seul ne prouve toujours pas le signal. |
| WinUI sous Linux, Xbox/Game Pass local, NVAPI/DRS Windows, jeux Linux natifs | non applicable | Hors périmètre ; WinUI reste validé sur Windows. |
