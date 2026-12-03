# 42 — Mot de passe oublié, modification du profil et i18n du tunnel

> **Contexte.** Trois finitions autour du compte client : la réinitialisation
> de mot de passe en libre-service, la modification du profil, et la mise en
> français/anglais/arabe du tunnel de commande — dernière grande zone d'interface
> restée monolingue.

## Mot de passe oublié : le flux natif Keycloak, pas un formulaire maison

La réinitialisation est un **flux d'identité** : email, jeton d'action à durée
limitée, saisie du nouveau mot de passe, anti-bruteforce. Tout cela existe déjà
dans Keycloak — l'activer est un drapeau de realm, pas du code :

- `resetPasswordAllowed: true` dans `realm-shoppulse.json` (SMTP déjà configuré
  en docs/41) : la page de connexion Keycloak gagne « Forgot your password? » ;
- la page `/register` de la boutique pointe aussi vers ce flux
  (`/login-actions/reset-credentials?client_id=shoppulse-web`, URL construite
  depuis `Oidc:ValidIssuer` — l'émetteur public, pas le backchannel interne) ;
- trilingue et WCAG par les thèmes Keycloak, emails via Mailpit en dev.

> **Piège** : ne pas reconstruire ce flux côté boutique. Un formulaire maison
> « mot de passe oublié » qui appelle l'Admin API exposerait un oracle de
> comptes et dupliquerait une machine à états déjà éprouvée.

## Modification du profil : `/account/profile`

- `PUT /api/account/profile` (authentifié ; le `userId` vient du **jeton**,
  jamais du corps) : prénom, nom, email — validation identique à l'inscription.
- **Changement d'email = re-vérification obligatoire** : `emailVerified` repasse
  à faux, `VERIFY_EMAIL` redevient une action requise (login refusé — testé),
  nouvel email envoyé immédiatement. La même machinerie que docs/41, symétrique.
- L'interface se pré-remplit depuis les claims de session ; le compte de
  session garde ses anciens claims jusqu'à la prochaine connexion (affiché
  comme tel).

> **Piège vérifié par test** : la mise à jour partielle (`PUT` avec seuls les
> champs modifiés) ne doit **pas** désactiver le compte — le test asserte
> `enabled == true` après une mise à jour des seuls noms.

## i18n du tunnel de commande

`Checkout.razor` (étapes, paiement Stripe et simulateur, confirmation, récapitulatif,
message WhatsApp pré-rempli) et `ShippingFormView` basculent sur
`IStringLocalizer` — ~45 nouvelles clés ×3 langues, le français strictement
identique (les sélecteurs E2E du tunnel restent valides).

Deux décisions notables :

- **Validation du formulaire de livraison passée en manuel localisé** : les
  messages DataAnnotations du modèle Domain restaient en français dans une
  interface anglaise/arabe. Les annotations Domain restent en place (backstop
  serveur, inchangé) ; la vue valide elle-même et affiche les messages dans la
  langue du tunnel. Le Domain ne référence jamais les ressources UI
  (frontière NetArchTest).
- **Réutilisation maximale** : `Subtotal`, `Shipping`, `ShippingFree`,
  `TotalLabel`, `VatIncluded`, `CartTitle`, `DiscountWithCode`… existaient
  déjà (panier, docs/39).

## Vérification

- **Intégration** (`AccountTests.Profil_modification_et_email_a_reverifier`) :
  mise à jour des noms sans re-vérification et compte toujours actif ;
  changement d'email → `emailChanged`, email de vérification dans Mailpit à la
  nouvelle adresse, **grant refusé** jusqu'à re-vérification ; email déjà pris
  → 409 ; prénom vide → 400.
- **E2E** (`ForgotPasswordE2eTests`) : parcours navigateur réel — page
  Keycloak, « Forgot your password? », pseudo, email capté par Mailpit ;
  utilisateur jetable créé/supprimé via l'Admin API master de dev (jamais
  demo/client, dont le mot de passe sert aux autres tests).
- Suite complète locale : Api.Tests 23/23, E2E 13/13, A11y 10/10.

## Bilan

- le cycle de vie du compte est complet : création (docs/41), connexion,
  récupération, modification — tout reste chez le fournisseur d'identité ;
- l'i18n du tunnel ferme la dernière zone monolingue du parcours d'achat.

**Limites** (volontaires) : le changement de pseudo n'est pas proposé (risque
de collision avec les avis/commandes historiques qui affichent l'ancien nom) ;
la vérification du lien de réinitialisation s'arrête à la réception de l'email
(le formulaire de nouveau mot de passe est natif Keycloak) ; les messages
d'erreur de l'API restent en français (Limite i18n API, docs/39).
