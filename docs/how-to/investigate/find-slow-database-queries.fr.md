# Trouver les requêtes de base de données lentes

La vue **Database** liste les instructions exécutées par vos services, avec leur fréquence, leur lenteur et le temps total qu'elles ont pris. Elle lit les spans de base de données que Flare stocke déjà. Vous n'avez pas à modifier votre instrumentation.

Utilisez-la pour une requête lente à chaque exécution. Pour une requête rapide qu'une même demande exécute des dizaines de fois, voir [Trouver les requêtes N+1](find-n-plus-one-queries.fr.md).

## Trouver une requête lente

1. Ouvrez **Traces**, puis l'onglet **Database**.
2. Choisissez une fenêtre de temps, de 5 minutes à 24 heures. Vous pouvez aussi choisir un service ou un système de base de données, ou saisir une partie de l'instruction et appuyer sur Entrée.
3. Le tableau commence par le **p95** le plus élevé. Cliquez sur une autre colonne pour classer selon elle :
   - **Total time** montre ce qui occupe le plus la base. Une requête de 5 ms exécutée en permanence peut compter davantage qu'un rapport de 2 s.
   - **Rate** montre les instructions exécutées le plus souvent.
   - **Errors** montre les instructions qui échouent le plus.
4. Cliquez sur **Slowest trace** pour ouvrir la trace de l'appel le plus lent, avec ce span sélectionné.

Le tableau affiche jusqu'à 100 instructions. S'il y en a davantage, une note l'indique en dessous.

## Comment les instructions sont regroupées

Il y a une ligne par service, système de base de données et instruction.

- Un span est un span de base de données s'il porte `db.system.name` (ou l'ancien `db.system`).
- L'instruction est le texte de la requête (`db.query.text` ou `db.statement`) dont les littéraux chaîne et nombre sont remplacés par `?`. Une liste `IN` devient `IN (?)`, quelle que soit sa longueur.
- Si un span n'a pas de texte de requête, Flare utilise l'opération et la table, puis l'opération seule (`GET` pour Redis), puis le nom du span.

Si deux bibliothèques enregistrent le même appel, par exemple un ORM et son pilote de base de données, les deux spans sont comptés.

Avec l'[échantillonnage des traces](../../explanation/sampling-clustering-and-cost.fr.md) activé, les débits, erreurs, percentiles et temps totaux sont des estimations pour tous les appels, pas seulement pour ceux stockés.

## Interroger l'API

La page appelle `POST /api/traces/db-statements`. Tous les champs sont facultatifs :

```json
{
  "windowMinutes": 60,
  "service": "orders-api",
  "system": "postgresql",
  "search": "invoices",
  "sortBy": "TotalDuration"
}
```

`sortBy` vaut `P95` (par défaut), `TotalDuration`, `CallCount` ou `ErrorCount`.
