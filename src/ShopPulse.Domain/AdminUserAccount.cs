namespace ShopPulse.Domain;

/// <summary>Compte client tel que vu du back-office (docs/41) — identité portée
/// par Keycloak, jamais persistée dans la base de la boutique.</summary>
public record AdminUserAccount(
       string Id,
       string Username,
       string Email,
       bool Enabled,
       bool EmailVerified,
       bool StockManager,
       DateTimeOffset CreatedAt);
