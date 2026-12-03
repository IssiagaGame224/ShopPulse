namespace ShopPulse.Contracts;

/// <summary>Contrats partagés entre l'API et ses clients : client et serveur évoluent sans surprise.</summary>
public sealed record ProductDto(
       int Id,
       string Name,
       string Category,
       decimal Price,
       int Stock,
       string ImageUrl,
       string Description);

public sealed record PageDto<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record ProblemInfo(string Title, int Status, string? Detail);

/// <summary>Mise à jour de stock publiée sur le hub SignalR.</summary>
public sealed record StockUpdate(int ProductId, int Stock);

/// <summary>Demande de modification de stock (back-office, exercice du module 6).</summary>
public sealed record SetStockRequest(int ProductId, int Stock);

/// <summary>Décrément de stock transactionnel (achat) : refusé si le stock est insuffisant.</summary>
public sealed record DecrementStockRequest(int ProductId, int Quantity);

/// <summary>Soumission d'un avis client : la note (1 à 5) et le commentaire seulement —
/// l'auteur est déduit du jeton, jamais fourni par le client.</summary>
public sealed record UpsertReviewRequest(int Rating, string Comment);

/// <summary>Inscription d'un compte client (docs/41) : l'API crée le compte dans
/// Keycloak (Admin API) — vérification d'email obligatoire avant usage complet.
/// Prénom/nom requis : Keycloak 26 refuse le login d'un profil incomplet
/// (« Account is not fully set up »).</summary>
public sealed record RegisterAccountRequest(
       string Username, string Email, string Password, string FirstName, string LastName);

/// <summary>Activation/désactivation d'un compte (back-office, docs/41).</summary>
public sealed record SetUserEnabledRequest(bool Enabled);

/// <summary>Attribution/retrait du rôle stock-manager (back-office, docs/41).</summary>
public sealed record SetStockManagerRequest(bool Granted);

/// <summary>Modification du profil du client connecté (docs/42). Un changement
/// d'email repasse le compte en « non vérifié » et déclenche un nouvel email.</summary>
public sealed record UpdateProfileRequest(string FirstName, string LastName, string Email);

/// <summary>Changement de statut d'une commande (back-office) : « Pending », « Paid »,
/// « Shipped » ou « Cancelled » (chaîne pour garder Contracts sans dépendance Domain).</summary>
public sealed record SetOrderStatusRequest(string Status);

/// <summary>Session de paiement renvoyée au navigateur (Stripe.js ou simulateur dev).</summary>
public sealed record PaymentSessionDto(
       string PaymentIntentId,
       string ClientSecret,
       string? PublishableKey,
       bool Live);

/// <summary>Création de commande : les prix et le total sont recalculés côté serveur,
/// seuls produit et quantité sont fournis par le client (jamais de prix venu du navigateur).</summary>
public sealed record PlaceOrderLineRequest(int ProductId, int Quantity);

public sealed record PlaceOrderRequest(
       string Email,
       string FullName,
       string Address,
       string PostalCode,
       IReadOnlyList<PlaceOrderLineRequest> Lines,
       string? PromoCode = null);

/// <summary>Validation d'un code promo pour l'aperçu panier (SANS consommation —
/// la consommation a lieu dans la transaction de la commande).</summary>
public sealed record ValidatePromoRequest(string Code, decimal Subtotal);

/// <summary>Réponse de validation : le code normalisé, son type ("Percent"/"Amount"),
/// sa valeur, et la remise calculée pour le sous-total fourni. MinimumSubtotal
/// permet au panier de re-vérifier l'éligibilité quand les quantités changent (docs/37).</summary>
public sealed record PromoValidationDto(string Code, string Kind, decimal Value, decimal Discount,
       decimal? MinimumSubtotal);

/// <summary>Création d'un code promo (back-office). MinimumSubtotal null = pas de seuil.</summary>
public sealed record CreatePromoCodeRequest(
       string Code, string Kind, decimal Value, DateTimeOffset? ExpiresAt, int? MaxUses,
       decimal? MinimumSubtotal = null);

/// <summary>Activation/désactivation d'un code promo (back-office).</summary>
public sealed record SetPromoActiveRequest(bool Active);
