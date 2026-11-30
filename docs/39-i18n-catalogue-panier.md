# 39 — i18n des pages publiques : catalogue et panier

> **Contexte.** L'interface était trilingue partout **sauf** sur les pages
> publiques les plus vues : catalogue, fiche produit et panier étaient codés
> en dur en français (Limite assumée depuis docs/28). Cette évolution bascule
> ces pages — et leurs îlots (avis, stock, ajout panier, carte produit) — sur
> `IStringLocalizer` + `SharedResource.{fr,en,ar}.resx`.

## Périmètre

- `Catalog.razor` : filtres, tri, compteur de résultats, pagination, cartes.
- `ProductDetail.razor` : fil d'Ariane, prix, caractéristiques, produits liés,
  états de chargement/introuvable.
- `CartPage.razor` : lignes, quantités, récapitulatif, livraison/TVA, promo.
- `ProductReviewsSection`, `StockWatcher` (Features.Catalog) et `ProductCard`
  (ShopPulse.UI) — rendus dans ces pages, donc localisés avec elles.

≈ 50 nouvelles clés ×3 langues. Deux règles ont guidé le choix des clés :

1. **Le français rendu reste strictement identique** : les sélecteurs E2E
   ciblent les textes français (`Filtrer`, `Retirer`, `Code promo`…) — une
   traduction qui changeait le français aurait cassé la suite sans rapport
   avec l'i18n. Les clés fr reprennent donc **exactement** les chaînes d'origine.
2. **Réutiliser avant d'ajouter** : `PaginationLabel`, `PrevPage`, `NextPage`,
   `PageXofY`, `Subtotal`, `Shipping`, `ShippingFree`, `TotalLabel`,
   `VatIncluded`, `FilterAll`, `CatalogTitle` existaient déjà — un même concept,
   une seule clé.

Pluriels : `L.Plural` (extension de docs/08) pour « N avis » — l'arabe y gagne
ses 6 formes CLDR (`ReviewsCount.{zero,one,two,few,many,other}`).

## Le piège OutputCache : la locale ne voyage pas dans Accept-Language

Première vérification : `/en/catalog` anglais, `/ar/catalog` **français**
(avec `dir="rtl"`). Cause : la politique `catalog` (docs/05) variait la clé de
cache sur la query string et `Accept-Language` — mais la locale de ShopPulse
vit dans le **préfixe de route** (`/fr`, `/en`, `/ar` → `PathBase`, docs/08),
pas dans cet en-tête. Invisible avant cette évolution (le contenu du catalogue
était identique dans toutes les langues) ; dès qu'il s'est localisé, la
première requête servait sa langue à tous les préfixes. L'A11y ne l'a pas vu
non plus (axe teste la structure, pas la langue).

Correction : `VaryByValue(http => new KeyValuePair<string,string>("locale",
PathBase))` — le PathBase entre dans les clés de cache. Preuve : trois requêtes
fr/en/ar **séquentielles** rendent chacune la bonne langue.

> **Piège** : toute mise en cache d'une page localisée doit faire varier la
> clé sur la locale RÉELLEMENT utilisée pour le rendu — vérifier par trois
> requêtes consécutives, pas par une seule.

> **Piège 2 (alignement SDK)** : `SetVaryByValue` (extension récente) compile
> en SDK 10.0.102 local mais pas sur la CI (SDK « 10.0.x » plus ancien) —
> **compile à deux contre des SDK patchés différents**. Retenir
> `VaryByValue(Func<HttpContext, KeyValuePair<string,string>>)`, méthode stable
> depuis .NET 7.

## Vérification

- Build Release 0 avertissement, 0 erreur ; Architecture.Tests 14/14.
- **Trois langues, trois rendus** : `/fr`, `/en`, `/ar/catalog` servent
  chacun leurs libellés (arabe en entités numériques HTML — l'encodage Razor
  par défaut, le navigateur affiche l'arabe correctement ; RTL inchangé).
- Suite E2E **11/11** : les sélecteurs français sur `/fr` sont intacts.
- A11y : matrice étendue de 6 à **10 chemins** — fiche produit et panier
  désormais testés en `/en` et `/ar` (miroir RTL inclus), verts.

## Bilan

- les pages les plus vues rejoignent le reste du site : un même mécanisme
  (`resx` + `IStringLocalizer` + `L.Plural`), zéro ad-hoc ;
- le bogue OutputCache rappelle une règle générale : **la clé de cache doit
  porter tout ce qui change le rendu** — et la locale est un paramètre de
  rendu comme un autre.

**Limites** (volontaires) : les **messages d'erreur de l'API** (validation
promo, soumission d'avis) restent en français — ils vivent côté serveur, une
i18n API complète (négociation `Accept-Language` côté Minimal API) est une
évolution distincte ; le **tunnel de commande** (docs/32) n'est pas couvert —
« catalogue/panier » uniquement ; les noms/catégories produits restent en
français (données métier non traduites).
