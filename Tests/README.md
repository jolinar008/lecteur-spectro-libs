# Vérifications du cache v1.8.4

## Non-régression sur données synthétiques

Conserver un EXE v1.8.3 comme témoin, puis lancer depuis PowerShell :

```powershell
.\Tests\Verifier-Cache.ps1 -Temoin "<chemin vers l'EXE v1.8.3>"
```

Le script compile son outil, crée des acquisitions synthétiques et conserve les résultats dans un nouveau sous-dossier `Tests/Resultats-cache-*`, exclu du dépôt. Les 56 contrôles comparent au témoin les tableaux de valeurs, les masques, les bornes de couleur et les pixels, en incluant les changements de grille, calibration, miroir, zigzag, données et options, les caches endommagés, l'annulation et les erreurs d'écriture. Les acquisitions de l'utilisateur ne sont pas modifiées.

## Mesures de durée

`Benchmark184.cs` se compile comme un exécutable x64 .NET Framework avec les références `System.Drawing.dll` et `System.Web.Extensions.dll`. Ses quatre arguments sont : le lecteur à tester, le dossier des voies, un dossier de sorties neuf et le dossier de cache. Lancer chaque essai dans un nouveau processus.

La sélection de vérification comprend Ni 339,2986/341,4764 nm, Mn 403,0755/403,3070 nm, Fe 385,9910/487,1320 nm et H 656,2800 nm. Elle requiert des voies couvrant ces plages ; les symboles désignent des cibles de vérification et ne prouvent pas la présence des éléments. Les dimensions sont lues dans les calibrations. Le zigzag est activé pour ce protocole : vérifier qu'il correspond à l'acquisition avant de réutiliser l'outil.

Par défaut : fond local, moyenne 10 × 10, palettes par élément et division par la cinquième cible Fe au seuil de 1 000 coups. L'outil sauvegarde les tableaux avant mise en couleur, les bitmaps, les rapports PDF/PNG/CSV et un relevé JSON. Comparer les résultats et les octets DAT lus, en plus des durées. Le cache système n'est pas purgé.

Les résultats produits sur des mesures personnelles restent hors du dépôt public.
