# Reprendre le Lecteur Spectro LIBS iLM avec Codex

## Version de référence

La version publiée est la [v1.5.5](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.5.5). Extraire le ZIP Windows complet, puis lancer l’exécutable avec .NET Framework 4.8. Les bases NIST ASD 5.12 et Aalto LASOLIBS sont incluses. Le [mode d’emploi](MODE-EMPLOI.txt) décrit les réglages et la compilation.

Ouvrir les mesures locales avec leur calibration `longueurs-onde-nm.json`. Vérifier le format, la largeur, les voies et Zigzag. Les mesures, calibrations personnelles et étalons restent locaux.

## État du lecteur

- **Cartographie** — Lecture U16 par blocs, prélecture et traitement parallèle. Cartes RGB, segmentation par ACP et k-means, spectres moyens par zone et cartes de contraste de raies.
- **v1.2** — Correction du fond SNIP par segment spectral et détection adaptative des pics à partir du bruit local.
- **v1.2.1** — Application de `miroir_x` depuis la calibration de chaque voie, en combinaison avec Zigzag. Le projet suppose que les spectromètres partagent la même grille d’acquisition. Le recalage automatique entre voies est écarté.
- **v1.4.0** — Ajustements gaussien et Voigt sur les pics détectés, estimation du centre et du R², exclusion des fenêtres touchant un canal saturé U16. Le classement NIST combine plusieurs raies, l’écart spectral, la qualité de l’ajustement et les interférences. Les modes 1.0.0 et 1.2.1 restent accessibles dans l’interface.
- **v1.4.1 et v1.4.2** — Panneau latéral pour l’acquisition et la cartographie, zoom du profil, lecture des pics au clic et sélection des concordances dans l’inspecteur.
- **v1.5.5** — La jauge NIST démarre à 20 % et reste réglable de 0 à 100 %. Elle filtre le classement et le rapport de l’assistant local. L’archive de release inclut le modèle CPU hors ligne.
- **Vérifications** — 29 contrôles reproduisent les résultats de la 1.2.1 en mode de comparaison, sur une et quatre voies. Les profils et l’exclusion d’un pic saturé ont aussi été testés sur des signaux simulés. L’indice sur 100 reste expérimental. Les candidats ambigus, dont le thorium dans certains essais, demandent une validation sur des matériaux connus. La validation graphique en usage réel reste à faire.

## Pistes pour les prochains travaux

| Priorité proposée | Travail | Vérification |
| --- | --- | --- |
| 1 | Ajouter à l’inspecteur un diagnostic inspiré d’ALIAS. Afficher les raies détectées, attendues mais absentes, interférées et hors couverture. Évaluer la détectabilité à partir du bruit local et mesurer la résolution spectrale par voie sur des raies isolées. | Comparer les modes 1.2.1 et 1.4 avec le diagnostic sur les mêmes spectres moyens. Tester d’abord Fe et Th, puis mesurer les erreurs sur des étalons connus. |
| 2 | Cartographier le rapport de deux aires de raies après correction du fond, avec les deux cartes d’origine. Signaler les pixels où le dénominateur est trop faible. Relier un nuage de points par zone à la carte. | Vérifier les cartes sur des zones documentées. Interpréter le rapport comme un rapport de signaux tant qu’une calibration quantitative reste à établir. |
| 3 | Étudier la fusion d’une micrographie optique RGB avec le cube LIBS. Recaler les deux modalités, équilibrer le poids des données optiques et LIBS, puis comparer les segmentations. | Comparer les grains visibles sur la micrographie avec les cartes LIBS, avant et après fusion. Le recalage concerne la micrographie et la carte LIBS. |

Pour une comparaison de motifs inspirée d’ALIAS, utiliser des émissivités calculées à partir de paramètres atomiques et tenir compte de la couverture et de la réponse instrumentales. La disponibilité des paramètres nécessaires dans les données de référence est à vérifier.

## Références de travail

- Álvarez-Llamas et al. (2024). Description du banc µ-LIBS à **1 kHz**, utilisé pour l’imagerie de pegmatites. [DOI 10.1039/D3JA00438D](https://doi.org/10.1039/D3JA00438D)
- Noël et al. (2025). **ALIAS**, identification des raies sur spectres moyens, avec comparaison aux émissivités théoriques, couverture des raies et gestion des interférences. [DOI 10.1016/j.sab.2025.107255](https://doi.org/10.1016/j.sab.2025.107255)
- Guerrini et al. (2026). Fusion d’une micrographie RGB et de la carte µ-LIBS du mortier de Saint-Irénée. Le § 3.1 décrit une acquisition à **1 kHz**, avec Avantes et Andor, de deux millions de points à 15 µm en environ 33 min. La marque de la platine reste à confirmer. [DOI 10.1016/j.sab.2026.107604](https://doi.org/10.1016/j.sab.2026.107604)
- Fabre et al. (2026). Imagerie multi-échelle des sulfosels, discrimination par le rapport As/Sb et effets du mélange spatial sur l’étendue apparente des inclusions. [DOI 10.1016/j.sab.2026.107658](https://doi.org/10.1016/j.sab.2026.107658)

## Point de départ pour un prochain chat Codex

Ouvrir ce dépôt et indiquer la piste à traiter. Partir du tag `v1.4.0` pour comparer les résultats, puis consulter `LecteurSpectro.cs` pour la lecture et la cartographie, `Identification.cs` pour NIST et l’inspecteur, `Detection.cs` pour SNIP et `Ajustement.cs` pour les profils et le classement. Compiler avec `Compiler-LecteurSpectro.ps1`. Relever la version, les paramètres, la couverture spectrale, les résultats comparatifs et les limites observées.
