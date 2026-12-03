# 41 — Comptes clients : inscription en libre-service et gestion back-office

> **Contexte.** Jusqu'ici, les comptes étaient importés en dur dans le realm
> (docs/14) : ni un visiteur ne pouvait créer son compte, ni l'administrateur
> gérer les siens. Cette évolution ajoute les deux, en gardant le principe
> fondateur : **l'identité vit dans Keycloak, la boutique ne stocke aucun
> compte** — l'API administre le fournisseur via son Admin REST.

## Inscription publique : formulaire intégré → Admin API Keycloak

- `POST /api/account/register` (anonyme, déjà couvert par le rate limiting
  global) : validation applicative (pseudo 3-32 `[a-zA-Z0-9-_.]`, email,
  mot de passe ≥ 8, prénom/nom obligatoires), unicité **pré-contrôlée** via
  l'Admin API (409 propres « pseudo pris » / « email pris », pas les erreurs
  brutes du fournisseur), puis création et **envoi immédiat de l'email de
  vérification** (SMTP = Mailpit en dev).
- **Vérification obligatoire** : le compte est créé avec la requiredAction
  `VERIFY_EMAIL`. Conséquence réelle sous Keycloak 26 : le login est refusé
  tant que l'email n'est pas vérifié (`invalid_grant / Account is not fully
  set up`) — vérifié par test, pas supposé.
- La page `/register` (feature Account, trilingue, WCAG : labels associés,
  hint de mot de passe, message `role=status`) appelle l'API via
  `IAccountRegistrationService` ; l'en-tête gagne un lien « Créer un compte ».

> **Piège** : Keycloak 26 refuse tout login d'un profil **sans prénom/nom**
> (« Account is not fully set up ») — le formulaire les demande donc, et
> l'API les valide. Symptôme déjà rencontré sans explication en phase de
> seed d'utilisateurs de test (docs/36) : même cause.

> **Piège 2 (régression Keycloak 26.8.2)** : l'Admin REST exige désormais
> l'audience `kc-admin-api` dans le jeton — le client `shoppulse-admin` doit
> porter ce scope par défaut, sinon **tous** les appels admin renvoient 401
> « Expected audience not available in the token » ([issue keycloak#54885](https://github.com/keycloak/keycloak/issues/54885)).
> Rôles du compte de service : `manage-users`, `view-users`, **`view-realm`**
> (la lecture des rôles du realm l'exige — 403 sinon).

## Gestion back-office : `/admin/users`

Sous `CanManageStock`, via `IUserAdminService` :

- **liste/recherche** (`GET /api/admin/users?search=`) — les comptes de
  service sont filtrés ; le rôle stock-manager est lu par mapping de rôles
  (N+1 assumé : volume = dizaines d'utilisateurs) ;
- **activer/désactiver** (`PUT …/enabled`) — un compte désactivé ne peut plus
  se connecter (grant refusé) ;
- **attributer/retirer le rôle stock-manager** (`PUT …/stock-manager`) — le
  rôle est visible dans la liste ET dans les prochains jetons (testé).

La page suit les conventions du back-office : tableau `.table-scroll`
accessible, recherche, état local mis à jour **seulement après succès**, 16
clés i18n ×3 langues.

## Vérification

- **Intégration** (`AccountTests`, Api.Tests 22/22) : inscription 201 +
  email de vérification **dans Mailpit à la bonne adresse**, validations 400,
  conflits 409, grant refusé avant vérification puis accepté après (la
  vérification elle-même est simulée par l'Admin API master, setup de test) ;
  rôle visible dans la liste et dans le jeton ; désactivation = grant refusé,
  réactivation = grant accepté ; client simple → 403.
- **E2E** (`RegisterE2eTests`) : parcours navigateur complet — formulaire,
  message de succès, email de vérification reçu dans Mailpit.
- La CI démarre désormais Mailpit avec Keycloak pour les tests d'intégration.

## Bilan

- la boucle « visiteur → compte vérifié → client » et « admin → comptes sous
  contrôle » sont closes sans déplacer l'identité hors du fournisseur ;
- trois régressions/comportements Keycloak 26 documentés (audience admin,
  profil complet, blocage pré-vérification) valent plus que le code : ils
  expliquent des échecs passés (le « Account is not fully set up » de docs/36).

**Limites** (volontaires) : pas de réinitialisation de mot de passe ni de
suppression (hors périmètre choisi — l'admin Keycloak reste disponible) ;
l'unicité pré-contrôlée crée une fenêtre de course (deux inscriptions
simultanées du même pseudo → le 409 de Keycloak devient 502) ; les messages
d'erreur de l'API restent en français (Limite i18n API) ; un administrateur
peut se retirer son propre rôle (Keycloak ne bloque pas, la session courante
reste valide jusqu'à expiration).
