# AGENTS.md — Projet ShopPulse

> Fichier destiné aux agents de codage IA. Il suppose que le lecteur ne connaît
> rien du projet. Tout le contenu du projet (code, commentaires, documentation,
> interface) est en **français** : rédiger dans cette langue.

## 1. Vue d'ensemble du projet

ShopPulse est une **boutique e-commerce complète** construite avec **.NET 10,
Blazor Server et PostgreSQL** : catalogue, fiche produit, panier, tunnel de
commande avec paiement Stripe, comptes clients (Keycloak/OIDC), back-office
(rôle `stock-manager`), stock temps réel (SignalR), emails transactionnels
(Mailpit en dev), accessibilité WCAG 2.2 AA et internationalisation fr/en/ar.

Le répertoire est à la fois :

- **un espace d'apprentissage** : le projet était le fil rouge du cours
  « Frontend Engineering avec .NET 10 et Blazor Server — 8 domaines, 160
  concepts » (`ShopPulse_Cours_261117_141854.pdf`, ~100 pages, extractible par
  `pdftotext` ; `frontend_engineering_160_concepts.md` liste les concepts) ;
- **une matière première pour un livre** : chaque étape terminée et vérifiée a
  donné un chapitre dans `docs/` (00 à 33), puis un manuscrit complet dans
  `docs/manuscrit/` (chapitres 01 à 10 + conclusion + à-propos) et `Livre/`
  (versions illustrées par chapitre + PDF final).

**État d'avancement : projet terminé.** Les 8 modules du cours (160 concepts),
le bonus déploiement Docker, puis la transformation en vraie boutique en 6
phases + refonte design sont achevés et vérifiés :

1. PostgreSQL 17 + EF Core 10 (migrations au démarrage) — `docs/11`
2. Catégories relationnelles, filtres/pagination/tri SQL, décrément de stock
   atomique — `docs/12`
3. Commandes persistées (prix recalculés serveur, transaction, idempotence par
   `Idempotency-Key`, emails Mailpit) — `docs/13`
4. Comptes clients (JWT bearer `MapInboundClaims=false`, `UserId`=sub,
   `/orders/me`, 404 anti-énumération, propagation du jeton Web→API en
   circuit, cookie `__Host-` à `Path=/`) — `docs/14`
5. Back-office (produit enrichi `Sku`/`OldPrice`/`Features` jsonb, `/api/admin/*`
   sous `CanManageStock`, machine de statuts + emails) — `docs/15`
6. Paiement Stripe (`IPaymentGateway` interchangeable : Stripe.net 49.2.0 si
   `Stripe:SecretKey` configuré, sinon simulateur dev ; Payment Intent
   idempotent ; **webhook signé = seule preuve de paiement** ; le chemin Stripe
   réel n'a pas été vérifié faute de clés) — `docs/17`

Plus : refonte design e-commerce (`docs/16`), livraison + TVA + restock
(`docs/18`), observabilité health checks + Serilog (`docs/19`), remboursements
+ tests d'intégration + suivi invité signé HMAC (`docs/20`), refresh token +
pattern Outbox + sondes live/ready (`docs/21`), CSP appliquée + i18n admin +
métriques Prometheus (`docs/22`), **sauvegardes PostgreSQL** (service `backup`
dans compose : pg_dump quotidien format custom, écriture atomique tmp+mv,
vérification `pg_restore --list`, rétention 7, restauration prouvée par
comptages — `docs/23`), **CSP `style-src 'self'`** (plus d'`unsafe-inline` —
aucun style inline dans l'app ; 2 tests E2E CSP permanents ; cookie `sp_locale`
enfin implémenté : les URL sans préfixe recevaient la culture de l'OS — clés
brutes en conteneur ; course panier/`CartSync` corrigée dans le tunnel ;
E2E verts — `docs/24`), **traces distribuées OTel → Jaeger** (spans
ASP.NET Core + HttpClient + `AddSource("Npgsql")`, export OTLP conditionné par
`OTEL_EXPORTER_OTLP_ENDPOINT`, `ConfigureResource(AddService)` sinon
`unknown_service:dotnet` ; service `jaeger` dans compose, UI 16686, API de
requête `/api/v3/traces` ; trace Web→API→SQL vérifiée — `docs/25`),
**alerting Prometheus + Alertmanager** (scrape de `/metrics`, 3 règles —
`ServiceDown`, `HighHttp5xxRate`, `SlowRequestsP95` — notification email via
Mailpit, chaîne prouvée par arrêt réel du conteneur web : `[FIRING]` reçu dans
Mailpit ; configs dans `docker/prometheus/` et `docker/alertmanager/` —
`docs/26`), **CI GitHub Actions** (2 jobs requis sur chaque PR : build + tests
rapides, E2E + A11y sur pile compose ; health check NpgSql résolu
paresseusement — `docs/27`), **avis clients** (table `reviews` : unicité
`(ProductId, UserId)` et `CHECK` 1–5 en base, upsert par client, auteur =
`preferred_username` du jeton, agrégat GROUP BY sans N+1 sur
`Product.AverageRating/ReviewCount`, îlot `ProductReviewsSection` sur la fiche,
étoiles `ProductCard`, modération `/admin/reviews` trilingue — `docs/28`),
**codes promo** (table `promo_codes` seedée `BIENVENUE10`/`FIXE5`, formule
unique `PromoDiscount.Compute` partagée panier/validation/commande, consommation
atomique en transaction — UPDATE conditionnel comme le stock, aperçu
`/api/promo-codes/validate` sans consommation, instantanés `PromoCode`/
`Discount` sur la commande, livraison offerte sur sous-total remisé, panier via
`CartState.PromoCode`/`ICartGateway.PromoCode`, admin `/admin/promo-codes` —
`docs/29`), **CD GHCR** (workflow `cd.yml` déclenché sur CI verte de `main`,
images `ghcr.io/<owner>/shoppulse-{api,web}` taguées SHA + latest, cache gha,
`GITHUB_TOKEN` suffit, GHCR exige des noms en minuscules ; consommation via
`docker/compose.images-override.yml` — `docs/30`), **accueil carrousel +
WhatsApp** (`HeroSlider` îlot interactif : pause WCAG 2.2.2, pause au
survol/focus, `prefers-reduced-motion` via module JS — jamais `eval`, bloqué
par la CSP ; h1 masqué pour nommer la page ; cibles tactiles ≥ 24 px ;
diapositives générées depuis le catalogue ; CTA WhatsApp = lien `wa.me` simple,
numéro en configuration `Store:WhatsApp` ; CTA contextuel sur la confirmation
de commande — référence + montant dans le message pré-rempli, molécule
`WhatsAppCta` — `docs/31`), **tunnel de commande pro** (layout 2 colonnes
façon joutech : étapes numérotées, carte « Votre commande » sticky — aperçu aux
règles serveur avant la commande, valeurs persistées après ; sélecteurs E2E
préservés ; piège Razor `@(x).ToString()` = texte littéral — `docs/32`),
**responsive mobile** (audit mesuré à 375 px : tables admin dans des conteneurs
`.table-scroll` accessibles — role=region, tabindex, jamais display:block ;
lignes de panier et nav en flex-wrap ; test E2E permanent « zéro défilement
horizontal » sur 375 px ; piège : --build Docker peut servir un vieux CSS —
vérifier DANS le conteneur, rebuild --no-cache — `docs/33`), **alertes métier**
(jauge observable `shoppulse_low_stock_products` côté API — collectée à chaque
scrape, seuil `Store:LowStockThreshold`, stock=0 volontairement exclu ;
fraîcheur des sauvegardes via le collecteur textfile de node-exporter — backup.sh
écrit `shoppulse_backup_last_success_epoch_seconds` après chaque archive vérifiée ;
3 règles — `LowStockProducts`, `BackupTooOld` (> 26 h), `BackupNeverSucceeded`
(`absent()`, critical) ; 10e service `node-exporter` ; chaîne prouvée par 3
déclenchements réels dans Mailpit + 1 RESOLVED — `docs/34`), **scan
d'images Docker** (3e job CI : build sans push des images api/web + Trivy via
son image Docker épinglée — CVE HIGH/CRITICAL = échec ; piège : trivy-action
référence un tag setup-trivy disparu, on lance le scanner en direct ; complète
l'audit NuGet par celui du système des images — `docs/35`), **pagination des
avis** (`GET /api/products/{id}/reviews?page=&pageSize=` — bornes dans le
service page ≥ 1 / taille 1..50, agrégat GROUP BY sur TOUS les avis au lieu
du Take(50) d'origine dont la moyenne était tronquée ; `ProductReviews` gagne
Page/PageSize/TotalCount ; pager en boutons dans l'îlot, page 1 prerendue ;
piège : un lambda minimal API ne peut pas avoir de paramètre par défaut —
nullables + repli sur les constantes — `docs/36`), **codes promo : montant
minimum** (`PromoCode.MinimumSubtotal` nullable + règle unique Domain
`IsEligibleFor(subtotal)` consommée par la validation sans consommation
(message 400 explicite), la création de commande (éligibilité vérifiée avant
consommation — un code sous le seuil ne brûle jamais d'utilisation) et les
aperçus panier/tunnel (re-vérifiés localement quand les quantités changent) ;
migration `AddPromoMinimumSubtotal`, champ admin « Seuil min. » i18n ×3, 2 clés
resx ; piège : « perte de données » du scaffolding = faux positif (UpdateData
redondants retirés) — `docs/37`), **sauvegarde externalisée 3-2-1** (copie de
chaque archive vérifiée vers un stockage objet S3-compatible — SeaweedFS en un
conteneur, car les images MinIO sur Docker Hub sont devenues privées et quay.io
refuse l'anonyme ; `backup.sh` installe `mc` via apk (binaire `mcli` en
Alpine — lien symbolique), crée le bucket de façon idempotente, échoue non
fatal ;
métrique d'upload en fichier séparé — son âge signale la panne ; règle
`BackupUploadTooOld` ; restauration depuis la copie externe prouvée par
comptages (203 produits / 274 commandes) ; piège : `-s3.port` requis, sinon
SeaweedFS écoute 8333 — `docs/38`), **i18n des pages publiques** (catalogue,
fiche produit, panier + îlots avis/stock/carte produit basculés sur
`IStringLocalizer` — ~50 clés ×3 langues, fr strictement identique pour
préserver les sélecteurs E2E, réutilisation des clés existantes, pluriels
CLDR « N avis » ; **piège corrigé : OutputCache « catalog » variait sur
Accept-Language mais la locale vit dans le préfixe (/fr /en /ar → PathBase) —
/ar servait le français ; `VaryByValue(PathBase)` (API .NET 7 — l'extension
`SetVaryByValue` compile sur SDK local 10.0.102 mais pas sur la CI : compiler
à deux contre des SDK patchés différents) ; A11y étendu de 6 à 10
chemins (fiche + panier en /en et /ar, RTL) ; Limite : messages d'erreur API
et tunnel de commande non couverts — `docs/39`), **déploiement vers un
serveur de test** (chaîne CD bouclée : serveur SSH simulé `docker/testserver`
(sshd + docker-cli + compose via apk, pilote le Docker de l'hôte via socket,
clé publique jetable gitignored) ; déploiement = `git archive` du commit →
`/srv/shoppulse` → `compose pull` GHCR anonyme → `up -d` projet
`shoppulse-test` avec `docker/compose.test-deploy.yml` (ports remappés 15xxx,
coexistence avec la pile de dev) → sonde de fumée ; services sans bind mount
uniquement sur la cible simulée (binds résolus côté démon — une vraie cible
déploie tout) ; workflow `deploy-test.yml` en workflow_dispatch (cible locale
hors CI) rejouant la procédure locale prouvée ; preuve : deux piles actives
côte à côte, boutique test servie sur :15026 depuis l'image GHCR —
`docs/40`), **comptes clients** (inscription en libre-service par formulaire
intégré → `POST /api/account/register` → création Keycloak Admin API
(client `shoppulse-admin` par service account) + vérification d'email
obligatoire (requiredAction VERIFY_EMAIL — le login est refusé tant que
l'email n'est pas vérifié, testé) + email immédiat (SMTP Mailpit) ;
back-office `/admin/users` : recherche, activer/désactiver, rôle
stock-manager ; pièges Keycloak 26 consignés : audience `kc-admin-api`
obligatoire depuis 26.8.2 (401 « Expected audience not available » sans ce
scope — issue #54885), `view-realm` requis pour lire les rôles, profil
SANS prénom/nom = « Account is not fully set up » (mystère de docs/36 enfin
expliqué) ; tests : Api 22/22 + E2E navigateur avec email Mailpit —
`docs/41`), **mot de passe oublié + profil + i18n tunnel** (reset natif
Keycloak : drapeau `resetPasswordAllowed` + lien depuis /register — jamais de
formulaire maison ; `PUT /api/account/profile` — userId depuis le jeton,
changement d'email = re-vérification obligatoire (login refusé, email
renvoyé), piège testé : le PUT partiel ne désactive pas le compte ; tunnel de
commande + formulaire de livraison localisés (~45 clés ×3 langues, fr
identique pour les E2E, validation du formulaire passée en manuel localisé —
les annotations Domain restent backstop) ; Api.Tests 23/23, E2E 13/13 —
`docs/42`).

Évolutions possibles (non faites) :
backend de traces persistant, i18n des messages d'erreur de l'API, cumul de
codes promo,
déploiement déclenché par push sur `main` (après une première cible réelle),
copie externe sur un hôte réellement distant (changer `MC_HOST_backup`).

## 2. Structure du dépôt

Solution **monolithe modulaire** au format `ShopPulse.slnx` (format par défaut
de .NET 10), avec versions NuGet centralisées (`Directory.Packages.props`) et
propriétés communes (`Directory.Build.props` : `net10.0`, C# 14,
`Nullable`/`ImplicitUsings` activés, `TreatWarningsAsErrors=true`, audit
NuGet bloquant sur vulnérabilités ≥ moderate).

```
src/
  ShopPulse.Domain/            # Modèles purs (Product, Order, Pricing) — aucune
                               # référence ASP.NET/EF Core (imposé par les tests
                               # d'architecture NetArchTest)
  ShopPulse.Application/       # Ports : IProductService, IOrderPlacer,
                               # IPaymentGateway, IOrderAdmin… + StoreConfig
  ShopPulse.Infrastructure/    # Adaptateurs : Persistence/ (EF Core, migrations,
                               # seed), clients HTTP (ProductApiClient…), Stripe,
                               # SMTP, cache, sanitizer HTML
  ShopPulse.Contracts/         # DTO partagés API ↔ clients (records)
  ShopPulse.SharedKernel/      # Types transverses sans dépendance : Store<T>,
                               # QueryClient, Result, IClock…
  ShopPulse.Modularity/        # IShopModule + ModuleCatalog + PluginLoader
  ShopPulse.UI/                # RCL design system : jetons CSS --sp-*, composants
                               # Atomic Design (Atoms/Molecules/Organisms/Templates),
                               # ressources i18n SharedResource.{fr,en,ar}.resx
                               # (~150 clés ×3 langues — 6 formes de pluriel en arabe)
  ShopPulse.Features.Catalog/  # RCLs métier (pages + composants + module DI) :
  ShopPulse.Features.Cart/     #   chaque feature enregistre SES services via
  ShopPulse.Features.Checkout/ #   XxxModule : IShopModule (frontières nettes,
  ShopPulse.Features.Account/  #   vérifiées par NetArchTest)
  ShopPulse.Features.Admin/
  ShopPulse.Api/               # Minimal API : /api/products, /api/orders,
                               # /api/admin/*, /api/promo-codes/*,
                               # /webhooks/stripe, /hubs/stock (SignalR),
                               # /health, /metrics, OutboxWorker
  ShopPulse.Web/               # Hôte Blazor Server : OIDC, sécurité, CSP,
                               # composition des modules via AddAdditionalAssemblies
tests/
  ShopPulse.Architecture.Tests/  # NetArchTest (frontières Domain/Features/UI)
                                 # + pluriels CLDR + contraste AA (7 méthodes)
  ShopPulse.Api.Tests/           # Intégration : WebApplicationFactory +
                                 # Testcontainers PostgreSQL + vrai Keycloak
                                 # (18 tests : matrice API, codes promo, avis)
  ShopPulse.E2E/                 # Playwright : checkout, compte, admin, CSP (×2),
                                 # accueil, responsive mobile, codes promo,
                                 # refresh token, avis — 11 tests + utilitaire
                                 # Screenshots (à lancer via --filter Screenshots)
  ShopPulse.A11y/                # axe-core WCAG 2.2 AA : 6 chemins couvrant
                                 # fr/en/ar (RTL inclus)
docs/                    # Chapitres 00 à 42 (un par étape), adr/, manuscrit/, images/
Livre/                   # Chapitres illustrés du livre + PDF final
docker/keycloak/         # realm-shoppulse.json importé au démarrage
docker/postgres/         # backup.sh (sauvegardes périodiques, service « backup »)
docker/prometheus/       # prometheus.yml + alert.rules.yml (alerting, docs/26 et 34)
docker/alertmanager/     # alertmanager.yml (notification email via Mailpit)
scripts/dev.ps1          # Démarrage dev Windows (conteneurs + build Release + 2 fenêtres)
docker-compose.yml       # Pile complète : db, backup, keycloak, mailpit, api, web,
                         # jaeger (traces), prometheus, alertmanager, node-exporter, s3 (11 services)
Skills.md                # Inventaire des compétences pratiquées (référence
                         # réutilisable pour de futurs projets)
```

## 3. Pile technique et architecture d'exécution

- **Runtime : .NET 10 (`net10.0`), C# 14, Blazor Server** (Static SSR +
  `InteractiveServer` via circuit SignalR). Aucun C# ne s'exécute dans le
  navigateur. Le mode de rendu se choisit **par page ou par composant** ; ne
  jamais tout rendre interactif par défaut.
- **API** : ASP.NET Core Minimal API, SignalR (`StockHub`), JWT Bearer,
  Rate Limiting, Request Timeouts, Problem Details (RFC 9457), OpenAPI en dev.
  Top-level statements + `public partial class Program;` pour
  `WebApplicationFactory`.
- **Données** : PostgreSQL 17, EF Core 10 (Npgsql 10.0.4), migrations appliquées
  au démarrage (idempotent, acceptable pour une instance unique),
  `DesignTimeDbContextFactory` pour `dotnet ef` depuis Infrastructure.
- **Cache** : `HybridCache` côté API (décorateur `CachedProductService`,
  invalidation par tag `"catalog"` à chaque écriture) ; `OutputCache` côté Web
  (politique `catalog` : vary query + `Accept-Language`, tag pour invalidation).
- **Identité** : Keycloak (OIDC + PKCE), cookie `__Host-shoppulse` chiffré
  (`HttpOnly`, `Secure`, `SameSite=Lax`, `Path=/` forcé), jetons côté serveur
  (`UserTokenStore` + refresh avec verrou), expiration inactivité 20 min +
  absolue 8 h.
- **Paiement** : `IPaymentGateway` — Stripe (Payment Intents, webhooks signés)
  ou `FakePaymentGateway` + endpoint `/fake-confirm` mappé **uniquement** sans
  clés.
- **Emails** : MailKit → Mailpit en dev ; **pattern Outbox** (`outbox_messages`
  écrit dans la transaction métier, `OutboxWorker` poll 2 s, retry ×5).
- **Observabilité** : Serilog structuré (propriété `Application`, `TraceId`),
  `/health/live` (processus) vs `/health` (JSON détaillé des dépendances),
  métriques OpenTelemetry → Prometheus sur `/metrics`, traces distribuées
  OTLP → Jaeger (UI 16686), alerting Prometheus → Alertmanager → email Mailpit.
- **Conteneurs** : `docker-compose.yml` = 11 services (db, backup, keycloak,
  mailpit, api, web, jaeger, prometheus, alertmanager, node-exporter, s3) avec DNS
  split-horizon
  autour de Keycloak (`--hostname-backchannel-dynamic`) et volume Data
  Protection pour le Web.

## 4. Build et exécution

Prérequis : SDK **.NET 10**, Docker Desktop, navigateur Chromium (tests E2E/axe).

```bash
# Build complet (vérifié : 0 avertissement, 0 erreur avec TreatWarningsAsErrors)
dotnet build ShopPulse.slnx

# Développement local (3 terminaux)
docker compose up -d db mailpit keycloak     # infrastructure seule
cd src/ShopPulse.Api && dotnet run           # API  → http://localhost:5299
cd src/ShopPulse.Web && dotnet run           # Web  → http://localhost:5026
# (l'API applique migrations + seed au démarrage)

# Ou tout-en-un sous Windows
powershell -ExecutionPolicy Bypass -File scripts/dev.ps1

# Toute la pile en conteneurs
docker compose up -d --build                 # ports 5026 (web), 5299 (api),
                                             # 8080 (keycloak), 5432 (db), 8025 (mailpit)

# Publication (jamais en dotnet watch pour la production)
dotnet publish -c Release -o out

# Audit des dépendances (déjà bloquant à la build via Directory.Build.props)
dotnet list package --vulnerable --include-transitive
```

Accès de développement :

| Quoi | URL / identifiants |
|---|---|
| Boutique | http://localhost:5026 (redirige vers `/fr/`) |
| Mailpit (emails capturés) | http://localhost:8025 |
| Keycloak | http://localhost:8080 — `demo`/`demo1234` (stock-manager), `client`/`client1234` |
| Paiement sans clés Stripe | bouton « Simuler le paiement (démo) » ; avec clés : `dotnet user-secrets set "Stripe:SecretKey" sk_test_...` (voir `docs/17`) |

## 5. Stratégie de tests

Pyramide vérifiée (les serveurs API + Web doivent tourner pour E2E et A11y) :

```bash
dotnet test tests/ShopPulse.Architecture.Tests   # 7 tests : règles NetArchTest
                                                 # (Domain isolé, Features sans
                                                 # dépendances croisées, UI sans
                                                 # accès aux données) + pluriels
                                                 # CLDR ar/fr + contraste AA
dotnet test tests/ShopPulse.Api.Tests            # 18 tests d'intégration
                                                 # (WebApplicationFactory + Testcontainers
                                                 # PostgreSQL + vrai Keycloak — Docker requis)
dotnet test tests/ShopPulse.E2E                  # 11 parcours Playwright
                                                 # (checkout, compte, admin, CSP ×2,
                                                 # accueil, responsive mobile, promo,
                                                 # refresh token, avis)
dotnet test tests/ShopPulse.A11y                 # axe-core WCAG 2.2 AA : 6 chemins
                                                 # (accueil, catalogue, produit, panier
                                                 # en /fr ; catalogue en /en et /ar)
```

- E2E et A11y acceptent des cibles configurables : `SHOPPULSE_APIURL` /
  `SHOPPULSE_WEBURL`.
- Les navigateurs Playwright doivent être installés une fois :
  `pwsh tests/ShopPulse.E2E/bin/Debug/net10.0/playwright.ps1 install chromium`.
- `Screenshots.cs` (E2E) est un utilitaire de capture visuelle, à lancer
  ponctuellement via `--filter Screenshots`.
- Vérification manuelle attendue pour certains parcours : navigation clavier
  pure, lecteur d'écran, onglet Réseau, injection XSS.

## 6. Conventions de code (à respecter dans tout ajout)

- **Langue** : documentation et textes d'interface en français ; l'anglais et
  l'arabe passent par `IStringLocalizer` + `SharedResource.{fr,en,ar}.resx`
  (~100 clés). Toute nouvelle clé doit exister dans les 3 langues.
- **Marqueurs du cours** : « Piège » signale une erreur fréquente, « Limite »
  ce que le code ne couvre volontairement pas. Les conserver et les utiliser
  dans tout ajout de documentation ou de commentaire.
- **Injection de dépendances** : **Scoped par défaut** pour tout état
  utilisateur (panier, favoris, formulaires) ; un Singleton ne porte jamais
  d'état utilisateur (`CatalogNotifier`, bus sans état, est la seule exception
  métier).
- **État au plus bas niveau utile** : filtres/page dans l'URL, liste produits
  dans un `QueryClient`, formulaire dans `EditContext`, thème en
  `CascadingValue`.
- **CSS** : propriétés logiques (`margin-inline-start`, pas `margin-left`)
  pour le RTL ; jetons `--sp-*` du design system ; contraste WCAG 2.2 AA
  (texte 4,5:1, bordures/focus 3:1) dans les deux thèmes ; **aucun style
  inline** (CSP `style-src 'self'`).
- **ARIA en Razor** : jamais d'attribut booléen nu — écrire
  `aria-expanded="@(_open ? "true" : "false")"`.
- **Interop JS / focus** : `FocusAsync` et l'interop JS attendent
  `OnAfterRenderAsync` ; jamais de `showModal()` pendant le prerender ;
  `@key` sur les nœuds focalisés ; jamais de `eval` (bloqué par la CSP).
- **Réseau** : tout cache a une règle d'invalidation ; tout appel réseau a un
  délai, une reprise et une annulation ; **ne jamais réessayer une écriture
  non idempotente** ; les prix sont toujours recalculés côté serveur.
- **Composants** : composition plutôt qu'héritage (`ChildContent`,
  `RenderFragment<T>`), `[EditorRequired]` pour les paramètres obligatoires,
  `[Parameter(CaptureUnmatchedValues = true)]` pour laisser passer `class` et
  `aria-*`.
- **Règle de rédaction** : après chaque étape terminée et vérifiée (build +
  exécution OK), rédiger ou mettre à jour le chapitre correspondant dans
  `docs/`, en français, avec une section par concept, les marqueurs « Piège »
  et « Limite », et un bilan.

## 7. Sécurité

Principe directeur : **tout ce qui vient du navigateur est non fiable**, y
compris dans Blazor Server.

- Blazor encode par défaut (`@valeur`) ; `MarkupString` n'est utilisé qu'avec
  `HtmlSanitizerService`.
- Cookie `__Host-` `HttpOnly` `Secure` `SameSite=Lax`, jetons côté serveur,
  antiforgery, validation du `returnUrl` (anti open redirect), expiration de
  session (inactivité 20 min + absolue 8 h).
- **CSP appliquée** (bloquante) avec nonce par requête (le `<ImportMap>` exige
  le nonce ; le JSON-LD aussi), `frame-ancestors 'none'`, HSTS hors dev,
  `style-src 'self'` sans `unsafe-inline` (docs/24).
- API : JWT bearer (`MapInboundClaims=false` — sinon `sub` est renommé),
  RateLimiter (100 req/min par utilisateur/IP), CORS strict, 404 plutôt que
  403 pour ne pas révéler l'existence d'une commande, signature HMAC en temps
  constant pour le suivi invité.
- Webhook Stripe : la signature validée est la **seule** preuve de paiement.
- NuGetAudit bloquant à la build (`Directory.Build.props`, NU1901–NU1904 en
  erreur).
- Secrets : `dotnet user-secrets` en dev, variables d'environnement en
  conteneur, **jamais dans le dépôt** (le `dev-secret-shoppulse` de
  docker-compose et le mot de passe PostgreSQL sont des valeurs de dev
  uniquement, documentées comme telles).

## 8. Accessibilité et internationalisation

- Objectif **WCAG 2.2 niveau AA**, vérifié par axe-core (accueil, catalogue,
  fiche produit, panier en français ; catalogue en anglais et en arabe —
  le miroir RTL de l'arabe est aussi testé).
- Locales `/fr/...`, `/en/...`, `/ar/...` : middleware `LocalePathMiddleware`
  (préfixe → `PathBase` + culture, cookie `sp_locale`, `Accept-Language` ; ne
  jamais rediriger `/api` ni `/_blazor`).
- HTML sémantique d'abord, skip links via `a11y.js` (car `<base href="/">`
  casse les ancres), `LiveAnnouncer` (`aria-live` injectés dans `App.razor`),
  pluriels CLDR (6 formes en arabe via `PluralRules.cs`, testées dans
  ShopPulse.Architecture.Tests), `<bdi>` pour isoler le texte latin en arabe.
- Le client HTTP transmet manuellement `Accept-Language` à l'API.

## 9. Workflow Git (obligatoire pour tout agent)

Adopté après coup (le projet a historiquement été développé sur `main`) :

- **`main` est protégée** : jamais de commit direct. Elle reste toujours verte
  (build + tests) et déployable.
- **Une branche courte par feature**, créée depuis `main` à jour :
  `feature/backend-<nom>` (API, infra, données), `feature/frontend-<nom>`
  (Web, UI, composants), `feature/<nom>` sans préfixe pour le full-stack.
  Pas de branches permanentes par agent : deux branches longues divergent et
  finissent en conflits — l'identité de l'agent vit dans le nom de branche et
  la PR.
- **Une feature full-stack = une seule branche, une seule PR.** Une feature
  est atomique : si l'API et le Web doivent changer ensemble pour rester
  verts, ils changent dans la même PR (sinon `main` passe au rouge entre les
  deux merges).
- **PR obligatoire vers `main`** : l'agent crée la PR (`gh pr create`), la
  décrit (quoi, pourquoi, vérifications), puis **demande la validation au
  propriétaire dans la conversation**. Jamais de merge sans accord explicite.
  Après merge : suppression de la branche (`gh pr merge --delete-branch`).
- **CI obligatoire** (`.github/workflows/ci.yml`, docs/27) : deux jobs requis —
  *Build + tests rapides* (build, NetArchTest, intégration Testcontainers +
  Keycloak) et *E2E + A11y* (pile compose complète + Playwright) — plus un
  3e job non requis *Scan vulnérabilités images* (Trivy, docs/35). Les deux
  statuts requis sont **imposés** par la protection de `main` : une PR rouge ne se
  fusionne pas. Le message de commit suit le style du dépôt : français,
  première ligne résumée, corps en puces (quoi + preuves : scores de tests).
- **CD** (`.github/workflows/cd.yml`, docs/30) : publié sur GHCR quand la CI
  se termine avec succès sur `main` (`workflow_run`) ; images
  `ghcr.io/<owner>/shoppulse-{api,web}` taguées SHA + `latest` ; un lancement
  manuel (`workflow_dispatch`) est possible.
- **CD de déploiement** (`.github/workflows/deploy-test.yml`, docs/40) :
  envoie la révision (`git archive`) vers un serveur SSH, `compose pull` GHCR
  et redémarre la pile de test ; déclenchement manuel, secret
  `DEPLOY_TEST_SSH_KEY`.

## 10. Points de vigilance pour un agent

- **Ne pas inventer de fonctionnalité** : le projet suit le cours PDF puis les
  phases documentées dans `docs/`. Vérifier `docs/` avant d'ajouter quoi que
  ce soit.
- **Alignement des versions** : les paquets `Microsoft.AspNetCore.*` et
  `Microsoft.Extensions.*` doivent rester sur la **même majeure que le runtime
  installé** (un `dotnet add package` sans version peut résoudre une majeure
  supérieure → `MissingMethodException` qui tue les circuits Blazor en
  silence). Versions centralisées dans `Directory.Packages.props` ; vérifier
  avec `dotnet --list-runtimes`.
- Les API .NET évoluent d'une version à l'autre : vérifier la documentation
  .NET 10 pour toute API dépendante de la version (ex. `RequestTimeoutPolicy`
  a déménagé de namespace entre .NET 8 et 10).
- **Pièges documentés à ne pas réintroduire** :
  - `using Serilog` rend `ILogger` ambigu → qualifier ;
  - le HttpClient de `WebApplicationFactory` route tout en mémoire → Keycloak
    exige un vrai `HttpClient` dans les tests d'intégration ;
  - le cookie `__Host-` exige `Path=/` — le PathBase de la locale (`/fr`)
    casserait la connexion en boucle ;
  - le bouton Rechercher de l'en-tête ne doit pas porter `sp-btn--primary`
    (sélecteur E2E du CTA panier) ;
  - rembourser **avant** la transition de statut d'annulation d'une commande
    payée ;
  - `scripts/dev.ps1` build en Release car le dossier `bin/Debug` peut rester
    verrouillé par d'anciens processus Windows (d'où les dossiers `bin-local/`
    présents dans le dépôt — artefacts de build, ne pas les modifier) ;
  - Docker `--build` peut servir un vieux CSS en cache — vérifier dans le
    conteneur, rebuild `--no-cache` si besoin (docs/33) ;
  - **`dotnet run` qui timeoute sur `localhost:5432`** (« Timeout during
    connection attempt » Npgsql) alors que les conteneurs sont sains : un
    relais **`wslrelay.exe` gelé** s'est accroché à `127.0.0.1:5432` (bind plus
    spécifique que le `0.0.0.0` de `com.docker.backend` — il gagne pour
    localhost). Il accepte le TCP mais ne transmet plus rien : un simple
    `connect()` réussit, seul un échange de données échoue (tester avec un
    vrai paquet, pas un simple connect). Remède : `wsl --shutdown` puis
    relancer Docker Desktop et `docker compose up -d` — même famille que
    l'incident des ports 5026/5299 (`compose.ports-override.yml`, docs/24).
- Les deux PDF à la racine ne sont pas tous indexables : le cours est
  extractible par `pdftotext` ; le diaporama « Architecture Universelle » est
  composé d'images (le visualiser page par page).
- Les numéros de version de paquets cités dans le cours sont des exemples :
  prendre les dernières versions stables au moment de l'installation.
