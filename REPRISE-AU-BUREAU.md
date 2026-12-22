# Version 1.10.0

[Release v1.10.0](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.10.0)

Comparaison configurable dans Rapide.cs et rapports à référence libre dans Rapport.cs. Consulter MODE-EMPLOI.txt et Tests/README.md. Les notes suivantes sont historiques.

# Reprendre le Lecteur Spectro LIBS iLM avec Codex

## Point de départ au 19 décembre 2026

La [release v1.8.3](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.8.3) est le témoin pour les futurs essais. Comparer les changements de main au [tag v1.8.3](https://github.com/jolinar008/lecteur-spectro-libs/tree/v1.8.3) avant de travailler. Conserver cette version pour les comparaisons.

- [ZIP Windows x64 complet](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.8.3/LecteurSpectro-ILM-Windows-v1.8.3.zip) · [Guide illustré de 18 pages](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.8.3/Guide_Avantes_Illustre_v1.8.3.pdf) · [Mode d’emploi](MODE-EMPLOI.txt)
- Extraire le ZIP entièrement sous Windows avec .NET Framework 4.8. Conserver NIST ASD 5.12, Aalto LASOLIBS et le dossier IA à côté de LecteurSpectro-Identification-ILM-Materiaux.exe. Le modèle fonctionne hors ligne sur CPU.
- Pour modifier le code, compiler avec [Compiler-LecteurSpectro.ps1](Compiler-LecteurSpectro.ps1) dans une copie de travail distincte du témoin. Garder les acquisitions, calibrations et étalons personnels hors du dépôt.

## v1.8.4 — cache disque et distribution complète

Le cache permanent de la cartographie rapide est implémenté dans [CacheCartographies.cs](CacheCartographies.cs) et [Rapide.cs](Rapide.cs), avec validation d'identité, empreinte du contenu, écriture atomique et repli sur le DAT. Les commandes de gestion sont dans la fenêtre de cartographie rapide. Voir [CACHE-DISQUE.md](CACHE-DISQUE.md).

La v1.8.3 a été conservée comme témoin. Les contrôles synthétiques de `Tests/Verifier-Cache.ps1` comparent les valeurs, les masques, les bornes et les pixels au témoin (56 contrôles passés). Une acquisition locale de quatre voies et 3,9 millions de spectres par voie a été comparée sur sept cartes, en nouveaux processus : valeurs, cartes et CSV identiques. Les rapports détaillés sont conservés hors du dépôt avec les données de travail. La création du cache doit être chronométrée séparément de sa réutilisation ; le cache système n'est pas purgé pour les essais.

La [release v1.8.4](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.8.4) fournit le ZIP complet avec le logo iLM, NIST, Aalto, le moteur et le modèle IA hors ligne, les sources et le mode d'emploi. Le ZIP n'embarque ni acquisition, ni entrée de cache personnelle. Dans l'essai local, le témoin prend 139,75 s et la création du cache 139,09 s ; trois nouveaux processus réutilisent ensuite les sept canaux en 0,166 à 0,169 s, pour 163,8 Mo de cache. Ces durées concernent le calcul seul sur ce poste et ne constituent pas une mesure de démarrage disque à froid.

## Test de référence de la 1.8.3 sur plaqueG_high_res_U16

Pour les raies connues, **Cartographie rapide…** est accessible sans identification préalable. Le guide montre ce parcours aux pages 2 à 5. Les données de laboratoire et les fichiers de test ne sont pas inclus dans le dépôt.

1. Ouvrir les quatre voies U16 avec horodatage et calibration. Vérifier 2 000 points par ligne, 8 000 lignes et zigzag activé. Chaque voie utile contient 15 999 744 spectres. Les horodatages contrôlés situent les 256 positions manquantes sur la dernière ligne.
2. Sélectionner Ni 339,2986 et 341,4764 nm sur 7315538SP, Mn 403,0755 et 403,3070 nm et Fe 385,9910 nm sur 7214028SP. Le menu NIST peut proposer des arrondis différents. Vérifier les canaux retenus, respectivement 339,322144, 341,487946, 403,089935, 403,291107 et 385,975037 nm.
3. Activer le fond local, les palettes par élément, la moyenne 10 × 10 et la division par Fe au seuil de 1 000 coups. Lancer le calcul complet. Le contraste est ramené à zéro si le centre moins la moyenne des canaux à ±7 est négatif. La division intervient après la moyenne des blocs complets. Les couleurs P2–P98 sont propres à chaque carte.
4. Dans **Générer un rapport**, garder les quatre rapports et laisser la référence Fe décochée. Choisir les trois formats. Le CSV utilise UTF-8, le point-virgule et la virgule décimale. X0 et Y0 sont les coordonnées du coin supérieur gauche à partir de zéro. Préserver les cellules vides et les zéros.
5. Contrôler 200 × 800 blocs, 160 000 lignes de données et 840 cellules vides dans chaque colonne de rapport. Le test local a retrouvé les cinq cartes de la 1.8.1 pixel par pixel et les valeurs numériques en mémoire avant mise en couleur. Le PDF A4 contient une image de 2 480 × 3 508 pixels par page. Tester aussi cinq cartes sur deux pages et le CSV seul.

**Mesure locale unique** — 131 197 900 800 octets lus en 747,26 s, puis 0,43 s pour les trois exports après libération du cache des canaux. Le rapport utilise les résultats du dernier calcul affiché. Ces temps dépendent du poste et du stockage. Ne pas les comparer directement au rendu orange pleine résolution de la 1.7.0.

**Interprétation** — Les deux rapports Mn/Fe augmentent vers le bas de la plaque. Les motifs Ni/Fe diffèrent davantage. Des raies du fer peuvent se superposer, notamment autour de 361,94 nm. Évaluer les décalages sur des raies isolées par voie. Éviter de conclure à une teneur sans étalonnage.

## Parcours d’identification automatique

1. Déposer le dossier des voies sur l’accueil. Vérifier le format, la largeur réelle du balayage, le zigzag et les voies actives. Pour les DAT, placer la calibration `longueurs-onde-nm.json` avec les mesures. Le nombre de spectres seul ne détermine pas les dimensions.
2. Afficher la carte RGB, cliquer sur un point et contrôler le repère et son spectre. Dans **Zones spectrales**, choisir **NIST ASD**, puis **Identifier les éléments**. F1 ouvre l’aide de la fenêtre principale.
3. Choisir une zone sur la carte ou dans la liste. Dans **Examiner la zone**, zoomer à la molette, cliquer sur un sommet et vérifier la ligne sélectionnée. Comparer les cartes de deux raies indépendantes avec Ctrl + clic. Chaque carte possède sa propre échelle.
4. Ouvrir **Comparer avec ALIAS**, puis **Comparer ALIAS et NIST**. Sélectionner un élément et comparer la moyenne mesurée en bleu à la simulation orange. Avec **Voir les raies**, vérifier que le même élément reste sélectionné.

## État du lecteur

- **Cartographie** — Lecture U16 par blocs, prélecture et traitement parallèle. Cartes RGB, segmentation par ACP et k-means, spectres moyens par zone et cartes de contraste de raies.
- **v1.2** — Correction du fond SNIP par segment spectral et détection adaptative des pics à partir du bruit local.
- **v1.2.1** — Application de `miroir_x` depuis la calibration de chaque voie, en combinaison avec Zigzag. Le projet suppose que les spectromètres partagent la même grille d’acquisition. Le recalage automatique entre voies est écarté.
- **v1.4.0** — Ajustements gaussien et Voigt sur les pics détectés, estimation du centre et du R², exclusion des fenêtres touchant un canal saturé U16. Le classement NIST combine plusieurs raies, l’écart spectral, la qualité de l’ajustement et les interférences. Les modes 1.0.0 et 1.2.1 restent accessibles dans l’interface.
- **v1.4.1 et v1.4.2** — Panneau latéral pour l’acquisition et la cartographie, zoom du profil, lecture des pics au clic et sélection des concordances dans l’inspecteur.
- **v1.5.5** — La jauge NIST démarre à 20 % et reste réglable de 0 à 100 %. Elle filtre le classement et le rapport de l’assistant local. L’archive de release inclut le modèle CPU hors ligne.
- **v1.6.1** — Comparaison hors ligne du classement NIST 1.4.3 ajusté et du coefficient de détection ALIAS. La simulation locale s’inspire de l’article de Noël et al. La couverture, les paramètres atomiques disponibles, la température, la densité électronique et la largeur instrumentale influencent les résultats. Ni le coefficient ni l’indice NIST ne donnent une concentration.
- **v1.7.0** — Accueil avec glisser-déposer, aide contextuelle, réglages avancés repliables, NIST par défaut, choix direct de la zone et raccourci ALIAS. Le numéro du mode NIST est indépendant de la version du lecteur.

- **v1.8.0** — Lecture U16 par voie, aperçu, traitement multicœur et cache RAM limité à la fenêtre et à la sélection du dernier calcul.
- **v1.8.1** — Palettes Ni, Mn et Fe, seuil de référence, moyennes par blocs et échelles indépendantes.
- **v1.8.2** — Menus NIST locaux liés, filtrage par préfixe et saisie manuelle. Le symbole choisi désigne une cible à vérifier.
- **v1.8.3** — Export hors ligne en C# des cartes choisies. Nom, titre, commentaire, date, logo, échelles et paramètres sont intégrés aux planches PDF et PNG.

## Où intervenir dans le code

| Fichiers | Fonction |
| --- | --- |
| [LecteurSpectro.cs](LecteurSpectro.cs) et [Parcours.cs](Parcours.cs) | Lecture, grille, cartographie, accueil et guidage |
| [Detection.cs](Detection.cs) et [Ajustement.cs](Ajustement.cs) | Fond, bruit, pics et ajustements |
| [Identification.cs](Identification.cs) | Inspecteur, sélection des raies et classement NIST |
| [Alias.cs](Alias.cs) et [AliasInspector.cs](AliasInspector.cs) | Simulation, comparaison et superposition |
| [Rapide.cs](Rapide.cs) | QuickEngine, cache, menus, moyennes, masques, couleurs et capture des valeurs numériques |
| [CacheCartographies.cs](CacheCartographies.cs) | Cache permanent des canaux, validation, empreinte, écriture atomique et gestion du disque |
| [Rapport.cs](Rapport.cs) | ReportForm, MapReport, CSV et assemblage PDF sans dépendance Python |
| [AssistantLocal.cs](AssistantLocal.cs) | Analyse locale et restitution des résultats |

## Validation et prochains travaux proposés

**Historique** — Les 29 contrôles de comparaison avec la 1.2.1 et les tests sur pics simulés sont antérieurs à la 1.8.3. Les relancer après toute modification de la détection ou des ajustements.

**Déjà essayé en 1.7.0** — Parcours graphique automatisé sur quatre voies Avantes U16, grille de 300 × 300, calcul des zones, inspection NIST, superposition ALIAS, retour au profil et carte RGB. La quatrième voie était incomplète. Cet essai vérifie le fonctionnement de l’interface. La justesse des attributions chimiques reste à évaluer sur des étalons.

**À reproduire avant de modifier le classement** — Sur le jeu local `coins1Euro_U16`, isoler l’anneau et le cœur. Conserver les mêmes pixels et les mêmes réglages pour le témoin et la nouvelle version. Tester les seuils 0 %, 20 % et 50 %. Pour chaque zone et chaque seuil, relever les rangs de Cu, Zn et Ni, l’indice NIST, le coefficient ALIAS, les raies retenues, les alternatives et la conclusion de l’assistant. Noter les voies, la calibration, les paramètres du plasma, les saturations et les données manquantes. Ne pas favoriser ces trois éléments dans le code. Vérifier aussi des matériaux de composition différente.

| Ordre proposé | Travail | Critère de vérification |
| --- | --- | --- |
| 1 | Tester les SIF, l’inférence CPU hors ligne et le parcours avec une personne qui découvre le lecteur sans PDF. | Relever les erreurs et les étapes nécessitant une aide. Vérifier que le rapport NIST reste lisible si le modèle est indisponible. |
| 2 | Expliquer les écarts entre ALIAS et NIST. Distinguer raie absente, masquée, hors bande ou trop faible au regard du bruit. Mesurer la résolution par voie. | Examiner les confusions Fe et Th sur des étalons connus. Comparer les faux positifs et les éléments manqués à la 1.8.3. |
| 3 | Évaluer un cache persistant des canaux avec invalidation si le DAT, la calibration, le miroir ou la grille changent. | Répéter à froid et à chaud sur les mêmes données. Relever durée, mémoire maximale et écarts numériques. |
| 4 | Étendre les rapports actuels de hauteurs de pics au rapport de deux aires après correction du fond et conserver les cartes individuelles. | Masquer les dénominateurs trop faibles. Valider sur des zones connues avant toute interprétation quantitative. |
| 5 | Étudier la fusion d’une micrographie optique RGB et de la carte LIBS. | Comparer les contours des grains avec et sans fusion. Le recalage concerne uniquement ces deux modalités. |

## Références de travail

- Álvarez-Llamas et al. (2024). Description du banc µ-LIBS à **1 kHz**, utilisé pour l’imagerie de pegmatites. [DOI 10.1039/D3JA00438D](https://doi.org/10.1039/D3JA00438D)
- Noël et al. (2025). **ALIAS**, identification des raies sur spectres moyens, avec comparaison aux émissivités théoriques, couverture des raies et gestion des interférences. [DOI 10.1016/j.sab.2025.107255](https://doi.org/10.1016/j.sab.2025.107255)
- Guerrini et al. (2026). Fusion d’une micrographie RGB et de la carte µ-LIBS du mortier de Saint-Irénée. Le § 3.1 décrit une acquisition à **1 kHz**, avec Avantes et Andor, de deux millions de points à 15 µm en environ 33 min. La marque de la platine reste à confirmer. [DOI 10.1016/j.sab.2026.107604](https://doi.org/10.1016/j.sab.2026.107604)
- Fabre et al. (2026). Imagerie multi-échelle des sulfosels, discrimination par le rapport As/Sb et effets du mélange spatial sur l’étendue apparente des inclusions. [DOI 10.1016/j.sab.2026.107658](https://doi.org/10.1016/j.sab.2026.107658)

## Contrôles complémentaires de non-régression

> Lis REPRISE-AU-BUREAU.md et vérifie les écarts entre main et v1.8.3. Commence par un test automatisé sur de petits DAT U16 synthétiques avec zigzag, miroir, ligne incomplète et Fe sous le seuil. Contrôle les valeurs CSV, les masques et la pagination avant de relancer plaqueG si le dossier est disponible. Distingue les résultats mesurés des hypothèses et conserve la version témoin.
