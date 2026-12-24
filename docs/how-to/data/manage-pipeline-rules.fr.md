# Comment extraire ou masquer des champs à l'ingestion

Configurez des **règles de pipeline** — extraction et masquage par expression
régulière, ainsi que l'analyse de corps JSON, appliqués aux logs avant leur écriture dans le stockage. Utilisez
l'extraction pour transformer un champ structuré (comme un identifiant
utilisateur ou un code de statut) contenu dans le message d'un log en un
véritable attribut interrogeable. Utilisez le masquage pour occulter des
données sensibles (comme un numéro de carte bancaire ou une adresse e-mail)
afin qu'elles ne soient jamais stockées en clair. Pour la conception derrière
cette fonctionnalité, voir
[ADR-0033](../../../docs-internal/adr/0033-pipeline-rules-extraction-redaction.md)
et [ADR-0034](../../../docs-internal/adr/0034-pipeline-rules-preview.md) (mode
d'aperçu).

Les règles de pipeline s'exécutent une seule fois, à l'ingestion — avant le
regroupement de motifs de Drain, et avant que quoi que ce soit n'atteigne
ClickHouse. Aperçu une règle avant de l'enregistrer (voir
[Aperçu d'une règle avant enregistrement](#aperçu-dune-règle-avant-enregistrement)
ci-dessous) pour confirmer qu'elle se comporte comme prévu, plutôt que de
l'enregistrer à l'aveugle.

## Prérequis

- Une instance Flare en cours d'exécution, accessible depuis un navigateur
  (au choix [autonome](../deploy/run-standalone.fr.md), [Aspire](../deploy/run-with-aspire.fr.md)
  ou via le [CLI](../deploy/run-with-cli.fr.md)), avec déjà des données qui arrivent.

## Créer une règle de masquage

![Liste des règles de pipeline : masquage, extraction et Parse JSON, dont une désactivée](../../screenshots/manage-pipeline-rules-en.webp)

1. Ouvrez le menu **⋯** en haut à droite et choisissez **Pipeline Rules**.
2. Cliquez sur **New rule**. Donnez-lui un nom (par ex. « Masquer les
   numéros de carte »).
3. Sous **Applies to**, restreignez éventuellement la règle à certains
   services ou niveaux de log, ou laissez-la sans portée (voir
   [Cibler une règle](#cibler-une-règle-ne-la-laissez-pas-sans-portée)).
4. Sous **Actions**, choisissez **Redact** et saisissez une expression
   régulière à faire correspondre (par ex. `\d{16}` pour un numéro de carte
   à 16 chiffres). Laissez le champ source vide pour masquer `Body`, ou
   saisissez une clé d'attribut pour masquer la valeur de cet attribut à la
   place. Le texte de remplacement est `***` par défaut.
5. Cliquez sur **Create rule**.

À partir de là, tout log correspondant à cette règle voit le texte
correspondant remplacé avant son écriture — y compris le modèle de motif que
calcule la fonctionnalité de regroupement de logs de Drain, de sorte qu'un
corps masqué ne fuite jamais non plus dans un modèle de cluster.

![Modification d'une règle qui masque les numéros de carte](../../screenshots/manage-pipeline-rules-2-en.webp)

Les noms de règles sont uniques (sans distinction de casse) : enregistrer une règle dont le nom est déjà pris par une autre est refusé avec un 409, ce qui permet aux outils de désigner une règle par son nom.

## Créer une règle d'extraction

1. Ouvrez **Pipeline Rules** → **New rule**.
2. Sous **Actions**, choisissez **Extract fields** et saisissez une
   expression régulière avec des **groupes de capture nommés** — le nom du
   groupe devient directement la nouvelle clé d'attribut. Par exemple,
   `user_id=(?<user_id>\d+)` appliqué à un corps du type
   « ...for user_id=42... » ajoute un attribut de log `user_id: "42"`.
3. Cliquez sur **Create rule**.

Les attributs extraits apparaissent comme n'importe quel autre attribut de
log — filtrables dans le Logs Explorer, utilisables comme condition de règle
d'alerte, au même titre qu'un attribut défini directement par l'application
source.

## Transformer un corps de log JSON en attributs

Si une application écrit une chaîne JSON comme corps de log (le
formateur JSON de Serilog, le formateur JSON de la console .NET, la
plupart des loggers structurés Node et Python), une seule règle
transforme chaque champ en attribut de log. Aucune regex n'est
nécessaire.

1. Ouvrez **Pipeline Rules** → **New rule**, et limitez la règle aux
   services qui écrivent du JSON.
2. Sous **Actions**, choisissez **Parse JSON**. Laissez le champ source
   vide pour analyser `Body`, ou saisissez une clé d'attribut dont la
   valeur est du JSON.
3. Facultativement, définissez :
   - **Key prefix** — ajouté devant chaque clé (par ex. `json.` donne
     `json.user.id`). Sans préfixe, une clé analysée écrase un attribut
     du même nom.
   - **Max depth** — le nombre de niveaux d'objets à aplatir (5 par
     défaut, 10 au maximum).
   - **Max keys** — le nombre maximal d'attributs écrits par log (100 par
     défaut, 500 au maximum).
4. Cliquez sur **Create rule**.

Un corps comme `{"msg":"login","user":{"id":7,"name":"ada"},"tags":["a","b"]}`
ajoute `msg=login`, `user.id=7`, `user.name=ada` et `tags=["a","b"]`.
Les clés imbriquées sont jointes par `.`. Les tableaux, et les objets
plus profonds que **Max depth**, sont conservés entiers sous forme de
texte JSON. Les valeurs `null` sont ignorées. Un corps qui n'est pas un
objet JSON est laissé tel quel, et le corps lui-même n'est jamais
modifié. Pour la conception, voir
[ADR-0070](../../../docs-internal/adr/0070-pipeline-rules-parse-json.md).

## Ajouter le pays et le réseau à partir d'une adresse IP

Une adresse IP n'indique ni où elle se trouve ni qui l'exploite ; cette
correspondance vient d'un fichier de recherche. Flare n'en inclut pas :
téléchargez d'abord un fichier `.mmdb`, par exemple GeoLite2 (MaxMind), DB-IP
Lite ou IPinfo Lite, et vérifiez ses conditions de licence.

1. Indiquez les fichiers à la fois à `Flare.Ingest` (qui enrichit les logs) et
   à `Flare.Api` (qui exécute l'aperçu), puis redémarrez-les. Avec Docker
   Compose :

   ```yaml
   # docker-compose.override.yml
   services:
     ingest:
       volumes: ["./geoip:/geoip:ro"]
       environment: &geoip
         GeoIp__LocationDatabase: /geoip/GeoLite2-City.mmdb
         GeoIp__AsnDatabase: /geoip/GeoLite2-ASN.mmdb
     api:
       volumes: ["./geoip:/geoip:ro"]
       environment: *geoip
   ```

   Renseignez l'un des fichiers ou les deux. Si un seul fichier contient les
   deux types de données, comme IPinfo Lite, `GeoIp__LocationDatabase` suffit.
   Sur Kubernetes, utilisez `extraVolumes`, `extraVolumeMounts` et `extraEnv`
   sous `ingest` et `api` (voir
   [Déployer avec Helm](../deploy/deploy-with-helm.fr.md)).
2. Ouvrez **Pipeline Rules** → **New rule**. Sous **Actions**, choisissez
   **Look up IP (GeoIP)** et saisissez l'attribut qui contient l'adresse, comme
   `client.address`.
3. Facultativement, définissez un **key prefix** : `client.` donne
   `client.geo.country.iso_code`.
4. Cliquez sur **Create rule**.

![Une action GeoIP sur client.address, avec l'aperçu montrant le pays, la région et la ville que recevrait chaque log échantillonné](../../screenshots/manage-pipeline-rules-4-en.webp)

Pour voir d'où viennent vos logs, affichez un panneau Logs de tableau de bord
sous forme de [carte des pays](../dashboards/build-custom-dashboards.fr.md#afficher-un-panneau-logs-sous-forme-de-carte-des-pays).

La règle ajoute les attributs pour lesquels vos fichiers ont des données :
`geo.continent.code`, `geo.country.iso_code`, `geo.region.iso_code`,
`geo.locality.name`, `as.number`, `as.organization.name`.
Les adresses privées comme `10.0.0.1` n'en reçoivent aucun. Si l'attribut
contient une liste `X-Forwarded-For`, la première entrée est utilisée ; un
client peut la falsifier, ne vous y fiez donc pas pour des décisions de
sécurité.

Pour stocker le pays mais pas l'adresse, ajoutez une action **Redact** après la
recherche, sur le même attribut, avec le motif `.+`.

Vous pouvez remplacer les fichiers à tout moment. Flare les vérifie chaque
minute (`GeoIp__ReloadInterval`), sans redémarrage. Les logs déjà stockés ne
sont pas modifiés. Pour la conception, voir
[ADR-0293](../../../docs-internal/adr/0293-pipeline-rules-geoip.md).

## Aperçu d'une règle avant enregistrement

![Aperçu : 20 journaux échantillonnés sur 20 seraient modifiés, avec le texte avant et après](../../screenshots/manage-pipeline-rules-3-en.webp)

Cliquez sur **Preview** dans la boîte de dialogue de création/édition, à
tout moment pendant que vous la remplissez — ce n'est pas conditionné à
l'enregistrement préalable. Flare récupère jusqu'à 20 des logs les plus
récents correspondant déjà à la condition **Applies to** de la règle et
exécute les actions que vous avez configurées sur chacun d'eux, en
mémoire, sans rien enregistrer ni toucher au trafic d'ingestion réel. Vous
verrez un résumé (« N sur 20 logs échantillonnés changeraient ») ainsi que
le texte avant/après de chaque log échantillonné, avec ceux qui changent
marqués.

L'aperçu s'exécute toujours sur les valeurs actuelles, non enregistrées,
des champs de la boîte de dialogue — même en éditant une règle déjà
enregistrée — afin de refléter le motif que vous êtes en train de saisir,
et non la dernière version enregistrée. Si aucun log ne correspond
actuellement à la condition, l'aperçu l'indique plutôt que d'afficher une
liste vide ; essayez d'élargir la condition ou de choisir un service dont
vous savez qu'il produit activement des logs.

## Cibler une règle (ne la laissez pas sans portée)

Une règle sans filtre de service, de niveau ni de recherche correspond à
**tous** les logs — le formulaire de création/édition affiche alors un
bandeau d'avertissement explicite, afin que ce soit une décision prise
délibérément plutôt qu'un effet accidentel. Préférez cibler le ou les
services spécifiques auxquels un motif est destiné, surtout tant que vous
n'avez pas encore confirmé qu'un nouveau motif se comporte comme prévu.

## Ordre d'exécution, quand plusieurs règles s'appliquent

Les règles s'exécutent dans leur ordre de création, chacune recevant le
résultat de la précédente. Si vous devez extraire un champ du corps
*original* avant qu'une autre règle ne le masque, créez d'abord la règle
d'extraction.

## Désactiver une règle sans la supprimer

Désactivez le bouton **Enabled** dans la boîte de dialogue de création/
édition (la ligne de la règle dans le tableau affiche alors un badge
**Disabled**). Une règle désactivée reste enregistrée mais cesse d'être
appliquée — utile pour mettre une règle en pause pendant une investigation
sans perdre sa configuration.

## Activer le masquage PII géré

Plutôt que d'écrire des règles regex à la main, `Flare.Ingest` fournit un
jeu de détecteurs intégré qui masque les adresses e-mail, les numéros de
carte bancaire (vérifiés par Luhn), les IBAN (vérifiés par modulo 97), les
JWT, les jetons `Bearer` et les clés privées PEM. Il est désactivé par
défaut. Activez-le par configuration de `Flare.Ingest` (redémarrage
nécessaire) ou depuis le tableau de bord (voir ci-dessous) :

```
PipelineRules__Pii__Enabled=true
# facultatif : restreindre les détecteurs (par défaut : tous)
PipelineRules__Pii__Detectors=Email,CreditCard,Jwt
```

Les détecteurs valides sont `Email`, `CreditCard`, `Iban`, `Jwt`,
`BearerToken` et `PrivateKey`. Chaque occurrence est remplacée par un
masque étiqueté, par exemple `[REDACTED:email]`. L'analyse porte sur le
corps de chaque log et sur les valeurs de ses attributs de log (pas sur les
attributs de ressource ou de portée ni sur les métriques), elle
s'exécute avant vos propres règles et avant le clustering de motifs. Les
suites de chiffres qui échouent à la somme de contrôle, comme les
identifiants de commande et les horodatages, sont laissées intactes. Il
s'agit d'une détection au mieux, sans garantie ; conservez des règles
personnalisées pour ce qui est propre à vos données. Définir
`PipelineRules__Enabled=false` désactive aussi le masquage géré.

Les spans sont aussi couverts : attributs de span, message de statut, et attributs d'événements et de liens de span (où se trouvent `exception.message` et `exception.stacktrace`) sont masqués de la même façon. Le nom du span n'est pas analysé.

Avant de l'activer, cliquez sur **Aperçu du masquage PII** (« Preview PII redaction ») sur la page Pipeline Rules. Il analyse jusqu'à 500 logs récents (ou spans, via l'onglet **Spans**) et montre ce qui serait masqué ; rien n'est écrit.

La même fenêtre propose **Analyser les champs pour PII** (« Scan fields for PII ») : une analyse en lecture seule qui liste les champs de corps ou d'attribut de log ressemblant à des PII, par détecteur, avec un compteur et un exemple masqué. Utilisez-la pour repérer où se trouvent les PII avant de choisir quoi activer.

### L'activer depuis le tableau de bord

Les administrateurs peuvent remplacer la valeur configurée sans redémarrage.
Dans **Settings > Pipeline rules**, la carte *Masquage PII géré* propose
**Suivre la configuration** (aucun remplacement, par défaut), **Activé** et
**Désactivé**. `Flare.Ingest` interroge le choix enregistré toutes les 30
secondes (`PipelineRules__RefreshInterval`), donc un changement s'applique en
environ ce délai sur chaque réplique. Le choix l'emporte sur
`PipelineRules__Pii__Enabled` ; la liste des détecteurs reste réservée à la
configuration. Le masquage n'est pas rétroactif : les événements déjà stockés
gardent leurs valeurs d'origine. Si le réglage ne peut pas être lu,
`Flare.Ingest` conserve la dernière valeur connue. Les membres voient la
carte ; seuls les administrateurs peuvent la modifier, et chaque changement
est écrit dans le journal d'audit (`pii-redaction-setting`).

## Les changements mettent un peu de temps à s'appliquer

Une règle nouvellement créée, modifiée ou désactivée met jusqu'à 30 secondes
à prendre effet — `Flare.Ingest` vérifie les changements de règles selon cet
intervalle plutôt que d'en être notifié instantanément. Cet intervalle est
fixe et n'est pas actuellement configurable depuis le tableau de bord.
