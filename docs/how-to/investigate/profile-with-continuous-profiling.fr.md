# Comment explorer les profils continus

Les profils montrent dans quelles fonctions votre code passe son temps CPU ou sa mémoire. Flare accepte le signal **profiles** d'OpenTelemetry sur les mêmes ports OTLP que les logs, les traces et les métriques, stocke chaque échantillon avec sa pile d'appels, et affiche le résultat fusionné sous forme de flame graph. Les échantillons pris pendant un span tracé portent les identifiants de ce span : vous pouvez donc passer d'un span lent au code qui s'exécutait.

OTLP profiles est en **Alpha** dans OpenTelemetry. Le format de transmission peut encore changer entre deux versions, donc revérifiez votre émetteur après une mise à jour.

## Envoyer des profils à Flare

Pointez un émetteur de profils OTLP vers les points d'accès que vous utilisez déjà :

| Transport | Adresse |
| --- | --- |
| gRPC | `localhost:4317` (`ProfilesService/Export`) |
| HTTP | `POST http://localhost:4318/v1development/profiles` (protobuf ou JSON) |

Les profils passent par la même authentification par clé d'ingestion, la même limite de taille de requête et les mêmes limites par clé que les autres signaux. Les pages **Ingestion** et **Pipeline** listent Profiles à côté de Logs, Traces et Metrics.

OTLP profiles est récent, donc peu d'émetteurs existent pour l'instant. L'OpenTelemetry Collector peut retransmettre les profils qu'il reçoit : démarrez-le avec `--feature-gates=service.profilesSupport` et définissez `profiles_endpoint: http://localhost:4318/v1development/profiles` sur son exportateur `otlp_http`. Si vous avez activé les [clés d'API d'ingestion](../admin/configure-authentication.fr.md#clés-api-dingestion), ajoutez la clé aux `headers` de l'exportateur. Les corps de requête compressés (gzip) sont acceptés.

Le récepteur `pprof` du Collector (v0.162, Alpha) lit des fichiers pprof et des points `/debug/pprof` Go, mais il émet pour l'instant des échantillons sans pile d'appels : un flame graph construit à partir de lui n'a que la racine. Flare vous le signale.

### Profiler toute une machine avec le profileur eBPF

L'émetteur pratique aujourd'hui est le **profileur eBPF** d'OpenTelemetry. Il profile chaque processus d'un hôte Linux sans modifier votre code et envoie les piles d'appels, y compris les frames Python, Java, .NET, Go et natives. Flare a été vérifié avec l'image `otel/opentelemetry-collector-ebpf-profiler` en **0.163.2**. Comme profiles est en Alpha, utilisez une version que vous avez testée et revérifiez après chaque mise à niveau.

Le conteneur exige `--privileged` et `--pid=host`, ainsi qu'un noyau avec BTF (toute distribution récente). Le profileur ne connaît pas vos noms de services : la configuration ci-dessous copie le nom de l'exécutable dans `service.name` ; sans elle, les profils atterrissent sous **(aucun service)**.

Enregistrez ceci sous `ebpf-profiler.yaml` :

```yaml
receivers:
  profiling:
    samples_per_second: 20
processors:
  transform/service:
    profile_statements:
      - context: resource
        statements:
          - set(attributes["service.name"], attributes["process.executable.name"]) where attributes["service.name"] == nil and attributes["process.executable.name"] != nil
exporters:
  otlp_grpc:
    endpoint: localhost:4317
    tls:
      insecure: true
    # headers:
    #   Authorization: Bearer <ingest key>
service:
  pipelines:
    profiles:
      receivers: [profiling]
      processors: [transform/service]
      exporters: [otlp_grpc]
```

Lancez-le à côté de Flare (pointez `endpoint` vers votre hôte Flare.Ingest ; si vous utilisez des [clés d'API d'ingestion](../admin/configure-authentication.fr.md#clés-api-dingestion), décommentez `headers`) :

```bash
docker run -d --name flare-ebpf --privileged --pid=host --network host \
  -v /sys/kernel/debug:/sys/kernel/debug -v /sys/kernel/tracing:/sys/kernel/tracing \
  -v $PWD/ebpf-profiler.yaml:/etc/otel/config.yaml:ro \
  otel/opentelemetry-collector-ebpf-profiler:0.163.2 \
  --config=/etc/otel/config.yaml --feature-gates=+service.profilesSupport
```

Sur **Docker Desktop**, la VM Linux ne monte pas debugfs ni tracefs, et le profileur échoue avec `neither debugfs nor tracefs are mounted`. Montez-les une fois à chaque démarrage de la VM :

```bash
docker run --rm --privileged --pid=host alpine nsenter -t 1 -m -- sh -c \
  'mount -t debugfs none /sys/kernel/debug; mount -t tracefs none /sys/kernel/tracing'
```

Ouvrez **Profiles**, choisissez un service comme `python3.12` et le type `samples`. Les frames des interpréteurs (Python, Java, .NET et autres) apparaissent par leur nom ; les frames natives restent `module+0xaddress`.

### Profiler une application .NET avec les liens vers les spans

Le profileur eBPF ne sait pas quel span exécutait un thread .NET, donc ses échantillons n'ont pas d'identifiant de trace. Pour les applications .NET
lancées sous [OpenTelemetry .NET Automatic Instrumentation](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation),
utilisez plutôt le plugin `Flare.AutoInstrumentation.Profiler`. Il envoie à Flare les échantillons du profileur continu de
l'auto-instrumentation, et chacun enregistre le span actif sur son thread : **View profile** fonctionne alors sur un span.

Il faut .NET 10 ou plus récent et l'auto-instrumentation **1.21.0**. L'API des plugins est expérimentale : utilisez la version
du plugin qui correspond à votre version de l'auto-instrumentation.

1. Ajoutez le paquet à l'application, pour que le plugin soit déployé avec elle :

   ```bash
   dotnet add package Flare.AutoInstrumentation.Profiler
   ```

2. Chargez le plugin au démarrage de l'application sous l'auto-instrumentation :

   ```bash
   export OTEL_DOTNET_AUTO_PLUGINS="Flare.AutoInstrumentation.Profiler.FlareProfilerPlugin, Flare.AutoInstrumentation.Profiler"
   export OTEL_SERVICE_NAME=checkout
   export OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318
   . $HOME/.otel-dotnet-auto/instrument.sh && dotnet run
   ```

   Si vous utilisez des [clés d'API d'ingestion](../admin/configure-authentication.fr.md#clés-api-dingestion), la clé déjà définie pour
   les traces vaut aussi pour les profils : `OTEL_EXPORTER_OTLP_HEADERS="Authorization=Bearer%20<clé>"`.

Les profils passent toujours par OTLP/HTTP, vers `<OTEL_EXPORTER_OTLP_ENDPOINT>/v1development/profiles`. Si vos traces passent par gRPC
sur le port 4317, définissez `OTEL_EXPORTER_OTLP_PROFILES_ENDPOINT=http://localhost:4318/v1development/profiles`.

Par défaut, la pile de chaque thread managé est échantillonnée une fois par seconde. Dans Flare, c'est le type `samples` : un compte par
thread et par échantillon. Les threads bloqués ou en attente sont échantillonnés aussi : on voit où passe le temps, pas seulement le CPU. Pour l'ajuster :

| Variable | Défaut | Rôle |
| --- | --- | --- |
| `FLARE_PROFILER_INTERVAL_MS` | `1000` | Fréquence d'échantillonnage des piles. Plus bas, on capte des spans plus courts mais l'application est suspendue plus souvent. |
| `FLARE_PROFILER_THREAD_SAMPLING` | `true` | Désactive l'échantillonnage des piles, par exemple pour n'envoyer que les allocations. |
| `FLARE_PROFILER_ALLOCATIONS` | `false` | Échantillonne aussi les allocations, en type `allocations`, en octets. |
| `FLARE_PROFILER_ALLOCATIONS_PER_MINUTE` | `200` | Nombre d'allocations échantillonnées par minute. |

Un span plus court que l'intervalle n'a souvent aucun échantillon, et n'a donc pas de bouton **View profile**. Si l'envoi
échoue, le plugin abandonne ce lot et écrit une ligne sur la sortie d'erreur de l'application, au plus une fois par minute.

### Essayer avec curl

Cette requête envoie un profil avec deux piles. Chaque échantillon désigne une pile par son indice, et une pile liste ses frames en commençant par la feuille. L'indice 0 de chaque table est l'entrée vide.

```bash
curl -s -X POST http://localhost:4318/v1development/profiles \
  -H 'Content-Type: application/json' \
  -d '{
  "resourceProfiles": [{
    "resource": {"attributes": [{"key": "service.name", "value": {"stringValue": "checkout"}}]},
    "scopeProfiles": [{
      "profiles": [{
        "sampleType": {"typeStrindex": 1, "unitStrindex": 2},
        "timeUnixNano": "'"$(date +%s)"'000000000",
        "durationNano": "10000000000",
        "samples": [
          {"stackIndex": 1, "values": ["70000000"]},
          {"stackIndex": 2, "values": ["30000000"]}
        ]
      }]
    }]
  }],
  "dictionary": {
    "stringTable": ["", "cpu", "nanoseconds", "main", "handle", "db.Exec"],
    "functionTable": [{}, {"nameStrindex": 3}, {"nameStrindex": 4}, {"nameStrindex": 5}],
    "locationTable": [{}, {"lines": [{"functionIndex": 1}]}, {"lines": [{"functionIndex": 2}]}, {"lines": [{"functionIndex": 3}]}],
    "stackTable": [{}, {"locationIndices": [3, 2, 1]}, {"locationIndices": [2, 1]}]
  }
}'
```

Ouvrez **Profiles**, choisissez le service `checkout` et le type d'échantillon `cpu` : vous verrez `main` > `handle` > `db.Exec`.

## Ouvrir la page Profiles

1. Ouvrez **Profiles** depuis le menu **More**.
2. Choisissez un **service**, un **type d'échantillon** (par exemple `cpu` ou `alloc_space`) et une fenêtre de temps. Les séries sont listées par service et type d'échantillon, car des valeurs de types différents ne peuvent pas être additionnées.
3. Le flame graph fusionne tous les échantillons de la fenêtre. La largeur d'une frame est sa part du total. Survolez une frame pour voir son total, son pourcentage et sa valeur **self**, la part passée dans cette frame et non dans les fonctions qu'elle appelle.
4. Cliquez sur une frame pour zoomer. **Reset zoom** revient au graphe complet.

Flare fusionne jusqu'à 5 000 piles distinctes. Au-delà, la page affiche **Truncated** et omet les piles les plus légères.

## Profiler un span

1. Ouvrez une trace. Les spans qui ont des échantillons de profil affichent une icône de flamme à côté de leur nom dans la cascade.
2. Cliquez sur l'icône, ou cliquez sur le span puis sur **View profile** dans le panneau du span.

La page Profiles s'ouvre avec uniquement les échantillons pris pendant ce span, et sa fenêtre de temps est placée au moment où ils ont été pris : cela fonctionne donc aussi pour les anciennes traces. Si le span a plusieurs types d'échantillon, un type mesurant le temps s'ouvre en premier ; changez-en avec le sélecteur de **type d'échantillon**. Le travail effectué dans les spans enfants appartient à ces spans : ouvrez leurs profils séparément.

Sans échantillon, il n'y a ni icône ni bouton. L'émetteur doit enregistrer le span actif sur chaque échantillon (le lien du profil vers `trace_id` et `span_id`), comme le plugin .NET décrit plus haut. Le profileur eBPF ne l'enregistre pas encore pour .NET. Cliquez sur **Clear** pour revenir au graphe actuel du service.

## Interroger l'API

```bash
# Quelles séries existent dans la dernière heure ?
curl -s -X POST http://localhost:8080/api/profiles/types \
  -H 'Content-Type: application/json' -d '{"windowMinutes":60}'

# L'arbre d'appels fusionné d'une série, éventuellement limité à un span
curl -s -X POST http://localhost:8080/api/profiles/flamegraph \
  -H 'Content-Type: application/json' \
  -d '{"service":"checkout","sampleType":"cpu","windowMinutes":60,"traceId":"<hex>","spanId":"<hex>"}'

# Quels spans d'une trace ont des échantillons ? Passez le début et la fin de la trace
curl -s -X POST http://localhost:8080/api/profiles/spans \
  -H 'Content-Type: application/json' \
  -d '{"traceId":"<hex>","fromUnixMs":1700000000000,"toUnixMs":1700000005000}'
```

La réponse du flame graph est un arbre `{ name, total, self, children }` sous une racine synthétique `all`. `sampleUnit` indique si les valeurs sont en nanosecondes, en octets ou un simple compteur.

## Limites

- Les données de profil n'ont pas encore de politique de rétention propre, comme les spans. La rétention de tous les signaux est suivie par un seul élément de la feuille de route.
- Les frames natives non symbolisées apparaissent sous la forme `module+0xadresse`.
