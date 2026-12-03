using Microsoft.Extensions.Configuration;
using ShopPulse.Domain;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShopPulse.Infrastructure;

/// <summary>Administration Keycloak côté API (docs/41) : création de comptes
/// clients (inscription publique) et gestion back-office. Identité par
/// client_credentials (shoppulse-admin, droits realm-management limités aux
/// utilisateurs) — l'API ne stocke AUCUN compte en base : l'identité appartient
/// au fournisseur. L'autorité OIDC (…/realms/shoppulse) donne base + realm.</summary>
public sealed class KeycloakAdminService(IHttpClientFactory factory, IConfiguration config)
{
       private string BaseUrl =>
              config["Oidc:Authority"]![..config["Oidc:Authority"]!.IndexOf("/realms/", StringComparison.Ordinal)];
       private string Realm =>
              config["Oidc:Authority"]![(config["Oidc:Authority"]!.IndexOf("/realms/", StringComparison.Ordinal) + 8)..];
       private string ClientId => config["KeycloakAdmin:ClientId"]!;
       private string ClientSecret => config["KeycloakAdmin:ClientSecret"]!;

       // ---- Inscription publique ----

       /// <summary>(id du compte créé, null) ou (null, message d'erreur lisible).</summary>
       public async Task<(string? Id, string? Error)> CreateUserAsync(
              string username, string email, string password,
              string firstName, string lastName, CancellationToken ct)
       {
              // Unicité contrôlée AVANT création : l'API renvoie des 409 propres,
              // pas les messages bruts de Keycloak. Deux requêtes, un usage rare.
              if (await FindByAsync("username", username, ct) is not null)
                     return (null, "username");
              if (await FindByAsync("email", email, ct) is not null)
                     return (null, "email");

              var payload = new
              {
                     username, email, firstName, lastName,
                     enabled = true,
                     emailVerified = false,                       // vérification obligatoire (docs/41)
                     requiredActions = new[] { "VERIFY_EMAIL" },  // imposée à la 1re connexion navigateur
                     credentials = new[] { new { type = "password", value = password, temporary = false } },
              };
              var response = await (await AdminAsync(ct)).PostAsJsonAsync($"{BaseUrl}/admin/realms/{Realm}/users", payload, ct);
              if (!response.IsSuccessStatusCode)
                     return (null, $"keycloak-{(int)response.StatusCode}");

              // L'id du compte : en-tête Location …/users/{id}.
              var id = response.Headers.Location?.ToString().TrimEnd('/').Split('/').Last();
              if (id is not null)
                     // Email de vérification immédiat (SMTP = Mailpit en dev) — l'action
                     // reste aussi exigée à la connexion : double filet.
                     await (await AdminAsync(ct)).PutAsync(
                            $"{BaseUrl}/admin/realms/{Realm}/users/{id}/send-verify-email", null, ct);
              return (id, null);
       }

       /// <summary>Met à jour le profil (prénom, nom, email). Si l'email change :
       /// emailVerified repasse à faux, VERIFY_EMAIL redevient une action requise
       /// (login refusé jusqu'à vérification) et un nouvel email part immédiatement.
       /// (id, emailChanged, null) ou (null, false, message d'erreur).</summary>
       public async Task<(string? Id, bool EmailChanged, string? Error)> UpdateProfileAsync(
              string userId, string firstName, string lastName, string email, CancellationToken ct)
       {
              var current = await (await AdminAsync(ct)).GetFromJsonAsync<KcUser>(
                     $"{BaseUrl}/admin/realms/{Realm}/users/{userId}", ct);
              if (current is null) return (null, false, "keycloak-404");

              var emailChanged = !string.Equals(current.Email, email, StringComparison.OrdinalIgnoreCase);
              if (emailChanged && await FindByAsync("email", email, ct) is not null)
                     return (null, false, "email");

              // Mise à jour partielle : les champs absents sont conservés par Keycloak.
              var payload = new { firstName, lastName, email };
              var response = await (await AdminAsync(ct)).PutAsJsonAsync(
                     $"{BaseUrl}/admin/realms/{Realm}/users/{userId}", payload, ct);
              if (!response.IsSuccessStatusCode) return (null, false, $"keycloak-{(int)response.StatusCode}");

              if (emailChanged)
              {
                     await (await AdminAsync(ct)).PutAsJsonAsync(
                            $"{BaseUrl}/admin/realms/{Realm}/users/{userId}",
                            new { emailVerified = false, requiredActions = new[] { "VERIFY_EMAIL" } }, ct);
                     await (await AdminAsync(ct)).PutAsync(
                            $"{BaseUrl}/admin/realms/{Realm}/users/{userId}/send-verify-email", null, ct);
              }
              return (userId, emailChanged, null);
       }

       // ---- Gestion back-office ----

       public async Task<IReadOnlyList<AdminUserAccount>> ListUsersAsync(
              string? search, int first, int max, CancellationToken ct)
       {
              var url = $"{BaseUrl}/admin/realms/{Realm}/users?first={first}&max={max}"
                     + (string.IsNullOrWhiteSpace(search) ? "" : $"&search={Uri.EscapeDataString(search)}");
              var users = await (await AdminAsync(ct)).GetFromJsonAsync<List<KcUser>>(url, ct) ?? [];

              // Les comptes de service (shoppulse-admin…) ne se gèrent pas ici.
              var accounts = new List<AdminUserAccount>();
              foreach (var u in users.Where(u => !u.Username.StartsWith("service-account-", StringComparison.Ordinal)))
              {
                     var roles = await (await AdminAsync(ct))
                            .GetFromJsonAsync<List<KcRole>>($"{BaseUrl}/admin/realms/{Realm}/users/{u.Id}/role-mappings/realm", ct)
                            ?? [];
                     // N+1 volontaire (Limite docs/41) : volume d'utilisateurs admin = dizaines.
                     accounts.Add(new AdminUserAccount(u.Id, u.Username, u.Email ?? "", u.Enabled,
                            u.EmailVerified, roles.Any(r => r.Name == "stock-manager"),
                            DateTimeOffset.FromUnixTimeMilliseconds(u.CreatedTimestamp)));
              }
              return accounts;
       }

       public async Task<bool> SetEnabledAsync(string userId, bool enabled, CancellationToken ct)
       {
              if (!await ExistsAsync(userId, ct)) return false;
              // Mise à jour partielle : PUT avec le seul champ modifié.
              var response = await (await AdminAsync(ct)).PutAsJsonAsync(
                     $"{BaseUrl}/admin/realms/{Realm}/users/{userId}", new { enabled }, ct);
              return response.IsSuccessStatusCode;
       }

       public async Task<bool> SetStockManagerAsync(string userId, bool granted, CancellationToken ct)
       {
              if (!await ExistsAsync(userId, ct)) return false;
              var role = await (await AdminAsync(ct))
                     .GetFromJsonAsync<KcRole>($"{BaseUrl}/admin/realms/{Realm}/roles/stock-manager", ct);
              if (role is null) return false;

              var body = JsonContent.Create(new[] { role });
              var url = $"{BaseUrl}/admin/realms/{Realm}/users/{userId}/role-mappings/realm";
              var response = granted
                     ? await (await AdminAsync(ct)).PostAsync(url, body, ct)
                     : await (await AdminAsync(ct)).SendAsync(new HttpRequestMessage(HttpMethod.Delete, url) { Content = body }, ct);
              return response.IsSuccessStatusCode;
       }

       // ---- Internes ----

       private async Task<bool> ExistsAsync(string userId, CancellationToken ct) =>
              (await (await AdminAsync(ct)).GetAsync($"{BaseUrl}/admin/realms/{Realm}/users/{userId}", ct)).IsSuccessStatusCode;

       private async Task<string?> FindByAsync(string field, string value, CancellationToken ct)
       {
              var users = await (await AdminAsync(ct)).GetFromJsonAsync<List<KcUser>>(
                     $"{BaseUrl}/admin/realms/{Realm}/users?{field}={Uri.EscapeDataString(value)}", ct);
              return users?.FirstOrDefault()?.Id;
       }

       /// <summary>HttpClient authentifié (jeton client_credentials). Un jeton par
       /// opération : les appels admin sont rares, la simplicité prime sur le cache.</summary>
       private async Task<HttpClient> AdminAsync(CancellationToken ct)
       {
              var http = factory.CreateClient();
              var grant = new FormUrlEncodedContent(new Dictionary<string, string>
              {
                     ["grant_type"] = "client_credentials",
                     ["client_id"] = ClientId,
                     ["client_secret"] = ClientSecret,
              });
              var tokenResponse = await http.PostAsync(
                     $"{BaseUrl}/realms/{Realm}/protocol/openid-connect/token", grant, ct);
              tokenResponse.EnsureSuccessStatusCode();
              var token = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
              http.DefaultRequestHeaders.Authorization =
                     new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
              return http;
       }

       private sealed record KcUser(
              [property: JsonPropertyName("id")] string Id,
              [property: JsonPropertyName("username")] string Username,
              [property: JsonPropertyName("email")] string? Email,
              [property: JsonPropertyName("enabled")] bool Enabled,
              [property: JsonPropertyName("emailVerified")] bool EmailVerified,
              [property: JsonPropertyName("createdTimestamp")] long CreatedTimestamp);

       private sealed record KcRole(
              [property: JsonPropertyName("id")] string Id,
              [property: JsonPropertyName("name")] string Name);
}
