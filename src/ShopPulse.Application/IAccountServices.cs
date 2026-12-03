using ShopPulse.Domain;

namespace ShopPulse.Application;

/// <summary>Port d'inscription publique (docs/41) : l'API crée le compte dans
/// Keycloak (Admin API) avec vérification d'email obligatoire — l'identité
/// appartient au fournisseur, la boutique ne stocke rien.</summary>
public interface IAccountRegistrationService
{
       /// <summary>Crée le compte et déclenche l'email de vérification.</summary>
       Task<RegistrationResult> RegisterAsync(
              string username, string email, string password,
              string firstName, string lastName, CancellationToken ct = default);

       /// <summary>Modifie le profil du client connecté (prénom, nom, email).
       /// Un changement d'email repasse le compte en non vérifié (docs/42).</summary>
       Task<ProfileResult> UpdateProfileAsync(
              string firstName, string lastName, string email, CancellationToken ct = default);
}

/// <summary>Port de gestion des comptes côté back-office (docs/41), sous
/// CanManageStock : liste/recherche, activation, rôle stock-manager.</summary>
public interface IUserAdminService
{
       Task<IReadOnlyList<AdminUserAccount>> ListAsync(
              string? search, int first = 0, int max = 50, CancellationToken ct = default);

       Task<bool> SetEnabledAsync(string userId, bool enabled, CancellationToken ct = default);

       Task<bool> SetStockManagerAsync(string userId, bool granted, CancellationToken ct = default);
}

/// <summary>Résultat d'une modification de profil (docs/42).</summary>
public abstract record ProfileResult
{
       public sealed record Ok(bool EmailChanged) : ProfileResult;
       public sealed record Invalid(string Message) : ProfileResult;
       public sealed record Failed(string Message) : ProfileResult;
}

/// <summary>Résultat d'une inscription — l'appelant distingue sans interpréter
/// de codes HTTP (même esprit que ReviewSubmitResult).</summary>
public abstract record RegistrationResult
{
       public sealed record Ok : RegistrationResult;
       public sealed record UsernameTaken : RegistrationResult;
       public sealed record EmailTaken : RegistrationResult;
       public sealed record Invalid(string Message) : RegistrationResult;
       public sealed record Failed(string Message) : RegistrationResult;
}
