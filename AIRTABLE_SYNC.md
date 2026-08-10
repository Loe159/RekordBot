# Synchronisation Airtable → RekordBot

RekordBot lit les morceaux préparés par l’application mobile dans Airtable, retrouve leur fichier dans la bibliothèque Rekordbox puis applique les qualifications via le `WorkflowImportService` existant.

## Fonctionnement

```text
RekordBot mobile → Airtable → RekordBot PC → base Rekordbox
```

La version PC travaille directement dans une copie sauvegardée de `master.db` : aucun XML intermédiaire n’est généré. Rekordbox doit être fermé pendant une synchronisation réelle. Les écritures de métadonnées, tags, cues et playlists restent transactionnelles. `--dryrun` ne modifie ni la base, ni Airtable.

## Configuration

```dotenv
AIRTABLE_TOKEN=pat...
AIRTABLE_BASE_ID=app...
AIRTABLE_TABLE_ID=tbl...
AIRTABLE_VIEW=
AIRTABLE_STATUS_FIELD=Statut
AIRTABLE_PENDING_STATUS=À préparer dans Rekordbox
```

Le token doit avoir `data.records:read` et `data.records:write` sur la base. `.env` reste local et ne doit jamais être commité.

## Champs lus

- `Spotify Track ID`
- `ISRC`
- `Titre`
- `Artiste`
- `Genre brut`
- `Énergie`
- `Mood`
- `Situation`
- `Lien Spotify`
- `Commentaire`
- `Statut`, uniquement pour sélectionner les lignes à traiter

Le Spotify Track ID peut être extrait d’un lien `open.spotify.com/track/...` ou d’une URI `spotify:track:...`.

## Matching déterministe

L’ordre est strict :

1. `Spotify Track ID`, seulement si le catalogue local fournit explicitement cet identifiant pour le candidat ;
2. `ISRC` exact après normalisation ;
3. `Titre + artiste` exact après normalisation.

Il n’existe aucun fallback sur le titre seul. Une ambiguïté ou un fichier absent bloque l’import et produit un diagnostic. `djmdContent.SrcID` n’est jamais interprété comme un Spotify Track ID : sa sémantique n’est pas suffisamment garantie.

Le chemin retrouvé est ensuite revérifié par `WorkflowTrackResolver` avant toute transaction Rekordbox.

## Retour Airtable

Chaque ligne traitée reçoit son propre `PATCH`, sans jamais modifier `Statut` :

- `État RekordBot` : `À traiter`, `Fichier trouvé`, `Fichier absent`, `Prêt pour Rekordbox` ou `Erreur` ;
- `Erreur RekordBot` : diagnostic d’absence, ambiguïté ou erreur d’import ;
- `Méthode de matching` : `Spotify Track ID`, `ISRC` ou `Titre + artiste` ;
- `Dernière synchro` : date UTC ISO 8601.

Une réussite aboutit à `Prêt pour Rekordbox`. Une correspondance dont le fichier n’existe plus aboutit à `Fichier absent`. Les ambiguïtés et erreurs d’import aboutissent à `Erreur`.

## Exécution

```powershell
dotnet run --project CueGen.Console -- --airtable-sync --dryrun
dotnet run --project CueGen.Console -- --airtable-sync
```

Toujours commencer par le dry-run sur la base visée. Pour la synchronisation réelle, RekordBot vérifie la fermeture de Rekordbox et crée une sauvegarde avant la première mutation.
