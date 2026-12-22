# Lecteur Spectro LIBS · iLM

**Version 1.10.0 · Cartographie et références au choix**

[Télécharger le ZIP Windows x64 complet](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.10.0/LecteurSpectro-ILM-Windows-v1.10.0.zip)

Extrayez le dossier entier dans un chemin court et accessible en écriture. Lancez **LecteurSpectro-Identification-ILM-Materiaux.exe**.

Ouvrez une acquisition DAT U16 horodatée et calibrée. Dans Cartographie rapide, ajoutez les raies à mesurer et leurs éventuelles références. Le bouton Comparer les normalisations produit deux ou trois vues pour chaque cible. Voir le [mode d’emploi](MODE-EMPLOI.txt).

La cartographie rapide conserve désormais sur disque les intensités centrales et les contrastes locaux des raies calculées. Après fermeture complète du lecteur, les mêmes canaux peuvent être rechargés sans relire le contenu des DAT. La première lecture reste nécessaire ; changer le seuil de référence, la palette, le fond ou la moyenne réutilise les canaux puis recalcule les cartes. Voir [le fonctionnement du cache](CACHE-DISQUE.md). La [v1.8.3](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.8.3) reste le témoin de comparaison.

Ouvrez le dossier des voies et vérifiez la grille ainsi que le zigzag. Deux parcours sont possibles.

- **Raies connues** — Cliquez directement sur **Cartographie rapide…** pour les DAT U16 calibrés. Choisissez un élément, puis une longueur d’onde. Lancez le calcul et utilisez **Générer un rapport** pour exporter les cartes en PDF, PNG et CSV. Les rapports entre raies sont des rapports de signaux.
- **Échantillon à explorer** — Choisissez **Zones spectrales** et **Identifier les éléments**. Examinez les candidats NIST puis comparez plusieurs raies avec ALIAS.

[Contexte et essais à reproduire avec Codex](REPRISE-AU-BUREAU.md) · [Télécharger le guide illustré v1.8.3 (PDF)](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.8.3/Guide_Avantes_Illustre_v1.8.3.pdf)

Lecteur Windows de spectres et de cartographies, avec identification assistée des matériaux et recherche de raies NIST. La version 1.4.0 ajuste les pics par profils gaussien et Voigt, repère les saturations U16 et classe les candidats NIST sur plusieurs raies. Les modes 1.2.1 et 1.0.0 restent disponibles pour comparer les résultats. L’indice sur 100 est expérimental et doit être vérifié sur des étalons. La correction horizontale suit le champ miroir_x de chaque calibration.

La version 1.4.2 ajoute la navigation dans le profil spectral. Cliquez sur un sommet pour lire sa longueur d’onde et son intensité et retrouver sa concordance NIST dans la liste. La molette contrôle le zoom. Le mode d’emploi détaille les trois modes NIST.

La v1.5.5 fixe le seuil NIST initial à **20 %** du pic concordant le plus fort de chaque élément. Le réglage de 0 à 100 % agit sur le classement NIST et sur le rapport de l’assistant local. Le bouton **Tout afficher** ramène le seuil à 0 %.

La v1.6.1 ajoute la comparaison ALIAS/NIST hors ligne et la superposition du spectre théorique. Dans l’onglet **ALIAS hors ligne**, choisissez **Superposer** ou cliquez sur sa ligne dans le tableau. La moyenne mesurée apparaît en bleu, la simulation en orange. Le [mode d’emploi](MODE-EMPLOI.txt) détaille les réglages et le zoom.

L’assistant fonctionne sur CPU et hors ligne dans un processus auxiliaire. Pour l’utiliser, extraire le **ZIP de release complet** et conserver le dossier `IA` à côté de l’exécutable. Ce dossier contient le moteur natif et le modèle.

## Reprendre le projet

La [fiche de reprise](REPRISE-AU-BUREAU.md) rassemble les nouveautés, les essais, les références scientifiques et les pistes pour continuer avec Codex.

## Télécharger

**Téléchargement : [release v1.10.0](https://github.com/jolinar008/lecteur-spectro-libs/releases/tag/v1.10.0)** — [ZIP Windows complet avec NIST, Aalto et le modèle IA (~506 Mo)](https://github.com/jolinar008/lecteur-spectro-libs/releases/download/v1.10.0/LecteurSpectro-ILM-Windows-v1.10.0.zip). Extraire le ZIP entièrement, puis lancer l'EXE. Le fichier `MODE-EMPLOI.txt` accompagne le programme ; `CACHE-DISQUE.md` explique la réutilisation des canaux après fermeture du lecteur.

| Contenu | Téléchargement |
| --- | --- |
| Programme Windows | [LecteurSpectro-Identification-ILM-Materiaux.exe](https://github.com/jolinar008/lecteur-spectro-libs/raw/refs/heads/main/LecteurSpectro-Identification-ILM-Materiaux.exe) |
| Sources, programme et archives des bases | [Dépôt complet en ZIP](https://github.com/jolinar008/lecteur-spectro-libs/archive/refs/heads/main.zip) |
| Base NIST ASD 5.12 utilisée par cette version · environ 7,9 Mo | [NIST-ASD-5.12.zip](https://github.com/jolinar008/lecteur-spectro-libs/raw/refs/heads/main/Bases/NIST-ASD-5.12.zip) |
| Références expérimentales Aalto · environ 15,1 Mo | [Aalto-LASOLIBS.zip](https://github.com/jolinar008/lecteur-spectro-libs/raw/refs/heads/main/Bases/Aalto-LASOLIBS.zip) |
| Base ChemiCam · facultative, plus de 5 Go | [Dépôt officiel et téléchargement](https://github.com/ocean-perception/chemicam_open_database) |

## Démarrer

1. Télécharger le dépôt complet en ZIP et extraire son contenu dans un dossier accessible en écriture.
2. Dans ce dossier, exécuter `Installer-Bases.ps1` avec PowerShell. Le script extrait les deux archives locales, après contrôle de leurs empreintes SHA-256. Il ne télécharge rien.
3. Lancer `LecteurSpectro-Identification-ILM-Materiaux.exe` sous Windows x64 avec .NET Framework 4.8.
4. Ouvrir les données et leur calibration. Sélectionner la base souhaitée dans le lecteur ; NIST ASD est proposée par défaut.

Si seul le programme a été téléchargé, extraire séparément les ZIP des bases **à côté de l'exécutable**, en conservant leurs dossiers internes :

```text
LecteurSpectro-Identification-ILM-Materiaux.exe
Aalto-LASOLIBS/
  elements/*_spectrum.csv
  mineraux/*_spectrum.csv
NIST-ASD-5.12/
  raies.txt
ChemiCam-Tokyo/                 (facultatif)
  calibrationDB/
  sampleDB/
  spectraDB/
Mes-etalons/                   (créé pour vos étalons)
```

Le logo est intégré au programme. Les mesures personnelles, calibrations de l'utilisateur et étalons ne sont pas inclus dans le dépôt. Les formats pris en charge comprennent U16 avec horodatage, Double Sylvain et Andor SIF. Le fichier `longueurs-onde-nm.json`, lorsqu'il existe, doit rester à côté du fichier de mesures concerné.

## Bases et provenance

**NIST ASD 5.12.** L'archive reprend le fichier tabulé `raies.txt` utilisé par cette version, son fichier de provenance et son inventaire de couverture. Récupération indiquée dans les métadonnées : 2 décembre 2026 ; 296 998 raies, 110 éléments. Il s'agit d'un export local, pas d'une copie exhaustive de tous les services NIST. Source et citation : [NIST Atomic Spectra Database](https://physics.nist.gov/PhysRefData/ASD/lines_form.html), [DOI 10.18434/T4W30F](https://doi.org/10.18434/T4W30F). Pour renouveler la base, conserver le format tabulé et les colonnes attendues par `Identification.cs` ; les conventions air/vide doivent rester compatibles avec le lecteur.

**Aalto LASOLIBS.** L'archive contient les 37 références d'éléments et 243 références de minéraux présentes dans l'installation de cette version. Les références théoriques sont exclues de cette archive. Les URL individuelles des CSV figurent dans [Bases/aalto-manifest.json](Bases/aalto-manifest.json). Sources : pages d'Ilkka Laine, Aalto University, [spectres des éléments](https://users.aalto.fi/~lainei1/pages/elements/), [spectres des minéraux](https://users.aalto.fi/~lainei1/pages/LIBS_minerals/) et [jeux de données](https://users.aalto.fi/~lainei1/pages/datasets/). Les références sont des spectres traités ; leurs conditions de mesure peuvent différer de celles de votre appareil.

**ChemiCam Tokyo.** Cette base de spectres sous-marins est facultative. Avec Git installé, ouvrir PowerShell dans le dossier du programme et exécuter :

```powershell
git clone --depth 1 https://github.com/ocean-perception/chemicam_open_database.git ChemiCam-Tokyo
```

Conserver notamment les deux calibrations `ChemiCamF_wavelength_new.txt` et `ChemiCamF_wavelength_20151212.txt`. Source : [ocean-perception/chemicam_open_database](https://github.com/ocean-perception/chemicam_open_database). Publication associée : Takahashi et al., *Quantitative in situ mapping of elements in deep-sea hydrothermal vents using laser-induced breakdown spectroscopy and multivariate analysis*, [DOI 10.1016/j.dsr.2020.103232](https://doi.org/10.1016/j.dsr.2020.103232).

Les bases proviennent de leurs auteurs respectifs. Conserver leurs attributions lors de leur utilisation. Les noms et couleurs de matériaux représentent des **propositions à vérifier**, pas une composition chimique quantitative certifiée.

## Compiler

Les sources C# indiquées dans le script et `Assets/logo-ilm.png` doivent être présents. Depuis le dossier des sources :

```powershell
powershell -NoProfile -File .\Compiler-LecteurSpectro.ps1
```

Le script utilise le compilateur C# du .NET Framework installé sous Windows, sans dépendance NuGet. Il produit l'exécutable à la racine du dossier et y incorpore le logo iLM.

## Optimisations incluses

- Lecture des cartographies par blocs, prélecture et traitement parallèle des spectres U16.
- Calcul des zones avec décodage unique et accumulation groupée.
- Calcul des cartes de raies et du contraste sans tri intégral des pixels.
- Mise en cache des références et des index de raies, avec invalidation quand les fichiers ou la calibration changent.
- Couleurs stables par matériau, fer `#C8CDD2`, et légende dans les exports.
- Repères de positions NIST dans une bande orange séparée du signal ; le filtre « Pics concordants uniquement » agit sur la liste et le graphique après vérification. Les repères ne représentent pas des intensités LIBS prédites. Les intensités relatives NIST dépendent des sources : [documentation NIST](https://physics.nist.gov/PhysRefData/ASD/Html/lineshelp.html).

Les résultats de durée dépendent du disque, du processeur, du cache et des dimensions des mesures. Les fichiers `SHA256SUMS.txt` permettent de contrôler le programme, les sources et les archives fournis.
