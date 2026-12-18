# Reprendre le Lecteur Spectro LIBS iLM avec Codex

## Point de départ au 18 décembre 2026

La [release v1.7.0](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.7.0) correspond au [code 49a7008](https://github.com/jolinar008/lecteur-spectro-libs/tree/v1.7.0). Utiliser ce tag comme témoin pour les prochains essais. Vérifier les changements intervenus sur main avant de commencer.

- [ZIP Windows x64 complet](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.7.0/LecteurSpectro-ILM-Windows-v1.7.0.zip) · [Guide illustré de 14 pages](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.7.0/Guide_Avantes_Illustre_v1.7.0.pdf) · [Mode d’emploi](MODE-EMPLOI.txt)
- Extraire le ZIP entièrement sous Windows avec .NET Framework 4.8. Conserver NIST ASD 5.12, Aalto LASOLIBS et le dossier IA à côté de LecteurSpectro-Identification-ILM-Materiaux.exe. Le modèle fonctionne hors ligne sur CPU.
- Pour modifier le code, compiler avec [Compiler-LecteurSpectro.ps1](Compiler-LecteurSpectro.ps1) dans une copie de travail distincte du témoin. Garder les acquisitions, calibrations et étalons personnels hors du dépôt.

## Parcours à vérifier en premier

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

## Où intervenir dans le code

| Fichiers | Fonction |
| --- | --- |
| [LecteurSpectro.cs](LecteurSpectro.cs) et [Parcours.cs](Parcours.cs) | Lecture, grille, cartographie, accueil et guidage |
| [Detection.cs](Detection.cs) et [Ajustement.cs](Ajustement.cs) | Fond, bruit, pics et ajustements |
| [Identification.cs](Identification.cs) | Inspecteur, sélection des raies et classement NIST |
| [Alias.cs](Alias.cs) et [AliasInspector.cs](AliasInspector.cs) | Simulation, comparaison et superposition |
| [AssistantLocal.cs](AssistantLocal.cs) | Analyse locale et restitution des résultats |

## Validation et prochains travaux proposés

**Historique** — Les 29 contrôles de comparaison avec la 1.2.1 et les tests sur pics simulés sont antérieurs à la 1.7.0. Les relancer après toute modification de la détection ou des ajustements.

**Déjà essayé en 1.7.0** — Parcours graphique automatisé sur quatre voies Avantes U16, grille de 300 × 300, calcul des zones, inspection NIST, superposition ALIAS, retour au profil et carte RGB. La quatrième voie était incomplète. Cet essai vérifie le fonctionnement de l’interface. La justesse des attributions chimiques reste à évaluer sur des étalons.

**À reproduire avant de modifier le classement** — Sur le jeu local `coins1Euro_U16`, isoler l’anneau et le cœur. Conserver les mêmes pixels et les mêmes réglages pour le témoin et la nouvelle version. Tester les seuils 0 %, 20 % et 50 %. Pour chaque zone et chaque seuil, relever les rangs de Cu, Zn et Ni, l’indice NIST, le coefficient ALIAS, les raies retenues, les alternatives et la conclusion de l’assistant. Noter les voies, la calibration, les paramètres du plasma, les saturations et les données manquantes. Ne pas favoriser ces trois éléments dans le code. Vérifier aussi des matériaux de composition différente.

| Ordre proposé | Travail | Critère de vérification |
| --- | --- | --- |
| 1 | Tester les SIF, l’inférence CPU hors ligne et le parcours avec une personne qui découvre le lecteur sans PDF. | Relever les erreurs et les étapes nécessitant une aide. Vérifier que le rapport NIST reste lisible si le modèle est indisponible. |
| 2 | Expliquer les écarts entre ALIAS et NIST. Distinguer raie absente, masquée, hors bande ou trop faible au regard du bruit. Mesurer la résolution par voie. | Examiner les confusions Fe et Th sur des étalons connus. Comparer les faux positifs et les éléments manqués à la 1.7.0. |
| 3 | Mesurer séparément la lecture DAT, le calcul RGB et la segmentation avant de choisir entre optimisation CPU et GPU. | Répéter à froid et à chaud sur les mêmes données. Relever durée, mémoire maximale et écarts numériques. |
| 4 | Cartographier le rapport de deux aires après correction du fond et conserver les cartes individuelles. | Masquer les dénominateurs trop faibles. Valider sur des zones connues avant toute interprétation quantitative. |
| 5 | Étudier la fusion d’une micrographie optique RGB et de la carte LIBS. | Comparer les contours des grains avec et sans fusion. Le recalage concerne uniquement ces deux modalités. |

## Références de travail

- Álvarez-Llamas et al. (2024). Description du banc µ-LIBS à **1 kHz**, utilisé pour l’imagerie de pegmatites. [DOI 10.1039/D3JA00438D](https://doi.org/10.1039/D3JA00438D)
- Noël et al. (2025). **ALIAS**, identification des raies sur spectres moyens, avec comparaison aux émissivités théoriques, couverture des raies et gestion des interférences. [DOI 10.1016/j.sab.2025.107255](https://doi.org/10.1016/j.sab.2025.107255)
- Guerrini et al. (2026). Fusion d’une micrographie RGB et de la carte µ-LIBS du mortier de Saint-Irénée. Le § 3.1 décrit une acquisition à **1 kHz**, avec Avantes et Andor, de deux millions de points à 15 µm en environ 33 min. La marque de la platine reste à confirmer. [DOI 10.1016/j.sab.2026.107604](https://doi.org/10.1016/j.sab.2026.107604)
- Fabre et al. (2026). Imagerie multi-échelle des sulfosels, discrimination par le rapport As/Sb et effets du mélange spatial sur l’étendue apparente des inclusions. [DOI 10.1016/j.sab.2026.107658](https://doi.org/10.1016/j.sab.2026.107658)

## Exemple de demande pour une prochaine session Codex

> Lis REPRISE-AU-BUREAU.md et vérifie l’état de main. Garde la v1.7.0 comme témoin. Commence par reproduire le comparatif anneau et cœur aux trois seuils sans changer le classement. Présente les résultats par zone, les raies ambiguës et les essais impossibles faute de données. Propose ensuite une amélioration applicable à plusieurs matériaux.
