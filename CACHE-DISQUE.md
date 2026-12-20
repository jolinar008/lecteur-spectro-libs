# Cache permanent des cartographies · v1.8.4

Dans **Cartographie rapide…**, laisser **Cache permanent sur disque** coché. Le premier calcul lit les DAT et enregistre uniquement les canaux sélectionnés. Les mêmes canaux sont réutilisables après fermeture complète de la fenêtre et du lecteur.

Le dossier `Cache-Cartographies` est créé à côté de l'exécutable. Il est propre à cette installation : déplacer uniquement l'EXE ne transporte pas ce cache. Les acquisitions et leurs calibrations restent à leur emplacement d'origine et ne sont jamais modifiées. Sans accès en écriture au dossier du cache, le calcul continue à partir des DAT ; le diagnostic est disponible dans l'infobulle du bilan.

## Données conservées

Chaque entrée contient, pour une voie, un canal et une grille de calcul : l'intensité U16 au centre, le contraste positif après soustraction de la moyenne des canaux à ±7, et les positions absentes marquées NaN. Cela représente environ **6 octets par position et par canal**, plus un petit en-tête.

Le calcul des rapports, des moyennes, des masques et des couleurs continue à utiliser le même moteur que la v1.8.3. Les paramètres de présentation et de rapport sont appliqués après chargement des canaux.

## Réutilisation et invalidation

L'identité comprend le chemin absolu du DAT, sa taille, ses dates de modification et de création, le contenu de la calibration JSON, la grille spectrale en mémoire, X, Y, le zigzag, le miroir, le canal et le pas de l'aperçu. Le format de calcul du contraste est versionné. Une modification de ces données provoque une nouvelle lecture des canaux concernés.

Changer le fond affiché, le dénominateur, le seuil Fe, la moyenne ou la palette ne nécessite pas de relire les DAT : les intensités brutes et les contrastes sont déjà conservés. Une nouvelle raie absente du cache nécessite une lecture de sa voie ; les autres voies restent réutilisables.

Le contenu entier des DAT n'est pas haché à la réouverture, afin d'éviter précisément leur relecture. L'invalidation du DAT repose sur ses métadonnées : une modification faite avec un outil qui conserve volontairement taille, dates de création et de modification doit être suivie d'un effacement manuel du cache. Le contenu de la calibration est, lui, contrôlé entièrement.

Chaque entrée comporte sa clé, une taille attendue et une empreinte SHA-256 du contenu. Une entrée tronquée, incompatible ou dont l'empreinte est incorrecte est ignorée et recalculée. L'écriture passe par un fichier temporaire, puis un remplacement atomique ; une annulation ne publie pas une entrée incomplète.

## Gestion du cache

- **Garder en mémoire dans cette fenêtre** contrôle uniquement la RAM.
- **Libérer la RAM** conserve les fichiers de cache et les cartes affichées.
- **Vider le cache disque** efface les entrées de cette installation et libère la RAM, sans effacer les cartes déjà calculées, les DAT ou les autres fichiers.
- **Cache permanent sur disque**, décoché, désactive à la fois sa lecture et son écriture.
- Les anciennes entrées sont retirées lorsque les entrées de cache dépassent 4 Gio, en conservant la sélection active.

Le bilan affiche la durée, les Mo lus dans les DAT et le nombre de canaux récupérés en RAM ou sur disque. Son infobulle indique les octets de cache lus et écrits ainsi que le dossier utilisé. Les compteurs DAT concernent le calcul de cartographie, pas l'affichage initial d'un spectre lors de l'ouverture du lecteur.

## Contrôles

`Tests/Verifier-Cache.ps1 -Temoin <chemin de l'EXE v1.8.3>` compare les valeurs flottantes, les masques, les bornes de couleur et les pixels avec le témoin sur de petits DAT U16 synthétiques : zigzag, miroir, ligne incomplète, références faibles, valeurs nulles, changement de calibration et de DAT, données corrompues, annulation et cache indisponible.

Pour les mesures de durée, distinguer la première création du cache de sa réutilisation dans un **nouveau processus**. Ne pas présenter un essai comme un démarrage disque à froid lorsque le cache du système d'exploitation n'a pas été contrôlé. Comparer les tableaux numériques et les CSV, en plus des images.
