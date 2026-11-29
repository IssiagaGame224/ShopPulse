# 34 — Alertes métier : stock bas et fraîcheur des sauvegardes

> **Contexte.** Le chapitre 26 s'arrêtait aux questions *opérationnelles* (le service
> répond-il ? sert-il des erreurs ? est-il lent ?). Restaient deux questions
> **métier** sans réponse : « un produit approche-t-il de la rupture ? » et « la
> dernière sauvegarde de la base est-elle récente ? ». Cette évolution ajoute les
> métriques custom et les trois règles qui les surveillent, sur la chaîne déjà
> prouvée (Prometheus → Alertmanager → Mailpit).

## Métrique métier : jauge « stock bas » côté API

Les métriques d'ops viennent de l'instrumentation automatique (ASP.NET Core,
HttpClient). Une métrique métier, elle, doit être **déclarée explicitement** :

- `src/ShopPulse.Api/Metrics/StockMetrics.cs` crée un `Meter` nommé
  `ShopPulse.Api.Metrics` et une **`ObservableGauge`**
  `shoppulse_low_stock_products` : le callback interroge la base **à chaque scrape**
  (`COUNT` des produits dont le stock est `> 0` et `< Store:LowStockThreshold`,
  défaut 10) via une portée de services dédiée — le callback n'a pas de
  `HttpContext`, donc pas de `DbContext` courant.
- `Program.cs` enregistre le meter (`.AddMeter("ShopPulse.Api.Metrics")`) et
  **force l'instanciation** du singleton après `Build()` : un singleton jamais
  résolu ne créerait jamais l'instrument et la jauge serait absente de `/metrics`.
- Le seuil est configurable (`Store:LowStockThreshold`) ; le stock à zéro est
  **exclu** : c'est un état catalogue volontaire du seed (~1 produit sur 7),
  pas un signal de réapprovisionnement — l'alerter déclencherait une alarme
  permanente en développement.

## Métrique d'infra : âge de la dernière sauvegarde

Prometheus ne peut pas lire la date d'un fichier : le service `backup` (docs/23)
**publie** désormais son propre état, via le collecteur *textfile* de node-exporter :

- `backup.sh` écrit après chaque archive **vérifiée** (`pg_dump` + `pg_restore
  --list`) le fichier `/meta/shoppulse_backup.prom` —
  `shoppulse_backup_last_success_epoch_seconds <epoch>`, écriture atomique
  tmp+mv comme les dumps. `BACKUP_TEXTFILE_DIR` vide = fonctionnalité désactivée
  (hors conteneur).
- Nouveau service compose **`node-exporter`**, réduit à son collecteur textfile
  (`--collector.disable-defaults --collector.textfile`) : il ne rapporte que ce
  fichier, scrapé par un troisième job Prometheus `shoppulse-backup`. Volume
  `backupmeta` partagé entre `backup` (écriture) et `node-exporter` (lecture).

Deux alertes complémentaires, car deux pannes différentes : une métrique **vieille**
(`BackupTooOld` : `time() - … > 26 h`, intervalle 24 h + marge) et une métrique
**absente** (`BackupNeverSucceeded` : `absent(…)`, *critical* — jamais de
sauvegarde réussie, ou exposition textfile cassée).

## Les trois règles ajoutées

| Alerte | Expression | `for` | Sévérité |
|---|---|---|---|
| `LowStockProducts` | `shoppulse_low_stock_products > 0` | 5 min | warning |
| `BackupTooOld` | `time() - shoppulse_backup_last_success_epoch_seconds > 93600` | 5 min | warning |
| `BackupNeverSucceeded` | `absent(shoppulse_backup_last_success_epoch_seconds)` | 30 min | critical |

## Vérification : trois déclenchements réels, trois emails

Comme au chapitre 26, aucune alerte n'est livrée sans avoir **sonné pour de vrai**.
Pour rester rapide, les `for:` ont été raccourcis à 30 s *le temps de la preuve*
(`sed` sur le fichier monté, restauré ensuite — la configuration commitée garde
5 min / 30 min), puis :

1. **Stock bas** — la base de dev contient déjà des stocks décrémentés sous le
   seuil par les tests E2E antérieurs : la jauge vaut 5, l'alerte passe
   `pending` puis `firing` ; Mailpit reçoit
   `[FIRING:1] LowStockProducts shoppulse-api (… warning)`.
2. **Sauvegarde vieille** — `sh -c "printf … 1000000000 > /meta/shoppulse_backup.prom"`
   (timestamp de 2001) depuis le conteneur backup : `BackupTooOld` **firing**,
   email reçu ; relancer `sp-backup.sh --once` restaure un timestamp frais et
   produit l'email **[RESOLVED]** — le chemin de résolution est aussi prouvé.
3. **Métrique absente** — suppression du fichier `.prom` : `BackupNeverSucceeded`
   **firing**, email `[FIRING:1] BackupNeverSucceeded (critical)` reçu.

Côté automatisé : `MetricsTests` (ShopPulse.Api.Tests, 19/19) vérifie que
`/metrics` expose bien `shoppulse_low_stock_products` avec une valeur numérique.

> **Piège** : l'exportateur Prometheus d'OpenTelemetry ajoute le label
> `otel_scope_name` au sample (`shoppulse_low_stock_products{otel_scope_name="ShopPulse.Api.Metrics"} 5`)
> — toute assertion ou règle écrite contre le nom nu doit l'anticiper (le nom
> reste le préfixe, donc les règles PromQL sont inchangées).

> **Piège** : le `Meter` étant `static`, chaque hôte de test créerait un callback
> de plus et la jauge renverrait N fois la valeur — l'instrument n'est créé qu'une
> fois (garde `Interlocked`).

> **Piège** : Git Bash convertit les chemins absolus passés à `docker compose exec`
> (`rm /meta/…` devient `C:/Program Files/Git/meta/…`) — passer par `sh -c "…"`.

## Bilan

- une métrique métier = une **question de gestion** (« faut-il réapprovisionner ? »,
  « pourra-t-on restaurer ? »), posée à la même chaîne de notification que l'ops ;
- le pattern *textfile* permet d'alerter sur **n'importe quel trait batch** sans
  code : tout script qui écrit un fichier `.prom` devient observable ;
- l'absence d'une métrique est elle-même une alerte (`absent()`), plus grave qu'une
  métrique vieille.

**Limites** (volontaires) : la rupture délibérée (stock = 0) n'est pas alertée ;
pas d'alerte nominative par produit (la jauge compte, elle ne liste pas) ; les
seuils (10 unités, 26 h) sont des points de départ ; node-exporter n'expose que le
textfile — les métriques système du conteneur restent hors périmètre.
