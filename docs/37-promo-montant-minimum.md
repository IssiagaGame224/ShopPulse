# 37 — Codes promo : montant minimum d'application

> **Contexte.** Les codes promo (docs/29) s'appliquaient à tout sous-total. Un
> code de bienvenue de −15 % sur un article à 12 € n'a pas de sens commercial :
> cette évolution ajoute un **seuil minimum** optionnel au code — valable dès
> X € d'achat, sans rien changer aux codes existants (null = pas de seuil).

## La règle vit dans le Domaine

`PromoCode` gagne `decimal? MinimumSubtotal` et une méthode unique :

```csharp
public bool IsEligibleFor(decimal subtotal) =>
       MinimumSubtotal is null || subtotal >= MinimumSubtotal;
```

Trois points d'application, **une seule règle** (même principe que
`PromoDiscount.Compute`, docs/29) :

1. **Validation sans consommation** (`POST /api/promo-codes/validate`) : sous le
   seuil → 400 avec un message actionnable (« Ce code est valable à partir de
   100.00 € d'achat. »). Le panier affiche ce message tel quel.
2. **Création de commande** (`EfOrderService`) : l'éligibilité est vérifiée sur
   le sous-total **recalculé serveur**, avant la consommation — un code sous le
   seuil ne consomme **jamais** d'utilisation (l'UPDATE conditionnel n'est même
   pas exécuté).
3. **Panier et tunnel** : l'aperçu `PromoPreview` porte le seuil ; quand les
   quantités changent, l'éligibilité est re-vérifiée localement — sous le
   seuil, la remise disparaît et un hint « valable dès X € » s'affiche.

> **Piège** : l'aperçu client est un confort, pas une autorité. Le serveur
> re-calcule le sous-total et re-vérifie le seuil à la commande — un navigateur
> modifié ne peut pas obtenir de remise sous le seuil.

## Persistance et administration

- Colonne `MinimumSubtotal numeric(18,2)` **nullable** sur `promo_codes`
  (migration `AddPromoMinimumSubtotal`) — les codes semés (BIENVENUE10, FIXE5)
  restent sans seuil, le schéma est rétro-compatible.
- Création back-office : nouveau champ « Seuil min. (€) », borné
  (positif ou absent, rejeté sinon) ; la colonne « Seuil min. » dans le
  tableau ; deux clés i18n ×3 langues (`PromoMinSubtotalLabel`,
  `ColMinSubtotal`).

> **Piège** : le scaffolding EF signale « perte de données possible » pour
> l'`UpdateData(null)` des lignes semées — un **faux positif** (colonne neuve,
> null est la valeur voulue). Les `UpdateData` redondants ont été retirés de la
> migration après vérification du script.

## Vérification

- **Intégration** (`PromoTests.Promo_minimum_subtotal_garde_validation_et_commande`,
  Api.Tests 21/21) : création à seuil 50 € ; seuil négatif refusé ; validation
  49,99 € → 400 explicite, 50 € → 200 ; **commande sous le seuil → 400 et
  `UsedCount` reste à 0** ; commande au-dessus → remise exacte.
- **Preuve réelle sur la pile locale** : création de `PROOFSEUIL` (−15 % dès
  100 €) via l'API d'administration, validation sous/au seuil conforme,
  désactivation ensuite.
- Build Release 0 avertissement, 0 erreur ; suite E2E 11/11 (le test promo
  existant utilise BIENVENUE10, sans seuil — inchangé).

## Bilan

- un seuil commercial de plus, zéro duplication de règle : le Domaine porte
  l'éligibilité, la base porte la colonne, les trois points d'application la
  consomment ;
- la consommation atomique reste le filet final : sous le seuil, aucune
  utilisation n'est brûlée.

**Limites** (volontaires) : pas de seuil par catégorie/produit (restriction
métier plus fine = évolution distincte) ; le tunnel affiche le code « appliqué »
sans remise sous le seuil plutôt que de bloquer la navigation ; pas de test E2E
dédié au seuil (couvert par l'intégration — un E2E ajouterait une connexion
admin au parcours promo existant).
