# Reprendre au bureau — travail du 10 décembre 2026

## Démarrer sur le PC du bureau

1. Télécharger le [ZIP prêt à l’emploi v1.0.0](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.0.0/LecteurSpectro-ILM-Windows-v1.0.0.zip) depuis la [release](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.0.0).
2. Extraire entièrement le ZIP dans un dossier accessible en écriture, puis lancer `LecteurSpectro-Identification-ILM-Materiaux.exe` (Windows, .NET Framework 4.8).
3. Les bases NIST et Aalto sont déjà installées à côté du programme. Lire `MODE-EMPLOI.txt`.
4. Les fichiers `.dat` sont déjà disponibles au bureau. Ouvrir les mesures et garder leur fichier de calibration `longueurs-onde-nm.json` à côté du `.dat` correspondant, s’il est utilisé pour cette acquisition. Vérifier format, dimensions, voies et Zigzag avant de calculer la carte.

## État du logiciel publié

- Lecture par blocs, prélecture et traitement parallèle des spectres U16 ; calcul des zones et cartes de raies optimisé.
- Références et index NIST mis en cache avec invalidation quand les données ou la calibration changent.
- Logo iLM intégré à l’EXE ; deux sources principales : `LecteurSpectro.cs` et `Identification.cs`. Script : `Compiler-LecteurSpectro.ps1`.
- Option Miroir X retirée de l’interface ; Zigzag conservé pour les acquisitions en aller-retour.
- Couleurs fixes par matériau ; fer en gris clair (`#C8CDD2`), légende à l’écran et dans les exports. Les matériaux restent des propositions à vérifier.
- NIST : repères orange de positions dans une bande séparée du signal, sans hauteurs d’intensité artificielles. Après « Vérifier avec NIST », « Pics concordants uniquement » filtre à la fois la liste et le graphique. Bleu = moyenne de zone ; vert = pixel sélectionné ; violet = raies sélectionnées.

## Contenu et vérifications de la release

- EXE iLM, sources, script de compilation et mode d’emploi.
- NIST ASD 5.12 : export de raies et métadonnées ; Aalto : 37 références d’éléments et 243 de minéraux.
- ChemiCam, facultative : [dépôt officiel](https://github.com/ocean-perception/chemicam_open_database) ; instructions dans le README. Elle n’est pas incluse dans le ZIP.
- 11 contrôles d’affichage passés ; 16 résultats d’identification et de recherche de raies identiques à la version précédente.
- ZIP extrait et vérifié : 291 empreintes correctes, logo incorporé, bases chargées et résultats conservés.
- Empreinte SHA-256 du ZIP v1.0.0 : `e5a1fad61c1b73b6b09ff9548b45c42acf351818a0c7c1ea7cafe5d79c20f9e1`.

## Continuer le développement

Les sources à jour sont dans ce dépôt : [lecteur-spectro-libs](https://github.com/jolinar008/lecteur-spectro-libs). Le tag `v1.0.0` conserve l’état exact de la release. Pour reprendre avec un assistant, lui donner ce dépôt et cette fiche, puis préciser la modification souhaitée.

Les mesures personnelles et étalons ne sont pas inclus dans le dépôt public.
