# 36 — Pagination des avis clients

> **Contexte.** La lecture publique des avis (docs/28) plafonnait à 50 avis
> (`Take(50)`) : invisible avec deux utilisateurs de dev, mais la cinquante-et-
> unième évaluation disparaissait silencieusement — et pire, la moyenne affichée
> n'était calculée que sur ces 50 plus récents. Cette évolution remplace le
> plafond par une vraie pagination.

## API : page bornée, agrégat sur tous les avis

- `EfReviewService.GetForProductAsync(productId, page = 1, pageSize = 5)` :
  bornes **dans le service** (`page ≥ 1`, `pageSize` 1..50 via `Math.Clamp`) —
  un seul endroit, valide pour tous les appelants, la query string non fiable.
- L'**agrégat change de périmètre** : une requête `GROUP BY` sur **tous** les
  avis du produit (comptage + moyenne), distincte de la requête de page
  (`ORDER BY CreatedAt DESC, Skip/Take`). Fini la moyenne tronquée aux 50
  derniers — une correction de bug autant qu'une évolution.
- `GET /api/products/{id}/reviews?page=&pageSize=` : les paramètres sont
  `int?` avec repli sur les constantes du service.
- `ProductReviews` (Domain) gagne `Page`, `PageSize`, `TotalCount` — la page
  porte sa propre méta-donnée, le client ne recalcule rien.

> **Piège** : un *lambda* minimal API ne peut pas déclarer de valeur par défaut
> (`int page = 1` = erreur de compilation) : paramètres **nullable** côté
> signature, repli sur les constantes dans le corps — la règle de borne reste
> dans le service, pas dans la signature.

## Web : pager dans l'îlot, état local

- `ProductReviewsSection` gère `_page` : le pager (motif du catalogue,
  `← Précédent` / `Page X / Y` / `Suivant →`, `aria-live="polite"` sur le
  compteur) n'apparaît que si `TotalPages > 1`. **Boutons, pas de liens** :
  l'état vit dans l'îlot interactif ; la query string reste réservée au
  catalogue (état dans l'URL, docs/03).
- La **page 1 reste prerendue** : le HTML statique de la fiche contient avis
  + pager (SEO et première paint inchangés), seuls les changements de page
  passent par le circuit.
- Après soumission : retour à la page 1 — l'avis fraîchement publié est le
  plus récent, il y est visible immédiatement.
- Aucune clé de ressource i18n nouvelle : la section avis reste en français
  (Limite héritée de docs/28, levée par la phase i18n dédiée).

## Vérification

- **Intégration** (`ReviewTests.Reviews_paginate_et_l_agregat_porte_sur_tous_les_avis`,
  Api.Tests 20/20) : deux avis (4★ et 2★), `pageSize=1` → `TotalCount=2`,
  moyenne **3.0** (prouve l'agrégat global), page 2 = l'autre auteur,
  `page=0` bornée à 1, page par défaut = taille 5.
- **Preuve UI réelle** : 6 avis insérés sur le produit 9 (utilisateurs créés
  via l'API d'administration Keycloak — puis nettoyés) ; le HTML prerendu de
  `/fr/product/9` contient `Page 1 / 2`, le bouton « Suivant → » et le
  `<nav aria-label="Pagination des avis">` ; l'API renvoie 5 avis puis le 6ᵉ
  en page 2, moyenne calculée sur les 6.
- **E2E** : `ReviewE2eTests` toujours vert (la nav n'apparaît pas à un seul
  avis — sélecteurs existants intacts).
- Build Release : 0 avertissement, 0 erreur.

## Bilan

- plafond magique remplacé par un contrat explicite (page, taille, total) ;
- la borne est **côté service**, pas dans la query string ni le client ;
- corriger la moyenne tronquée rappelle une règle : toute pagination porte
  deux requêtes — celle de la page, celle de l'agrégat.

**Limites** (volontaires) : pas de tri configurable (antichronologique fixe),
pas de choix de taille par l'utilisateur (5 fixe), les numéros de page ne sont
pas cliquables (Précédent/Suivant suffisent à un volume d'avis réaliste) ;
l'îlot recharge la page entièrement plutôt qu'ajouter — un « charger plus »
serait l'évolution naturelle.
