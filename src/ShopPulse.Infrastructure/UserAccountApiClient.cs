using ShopPulse.Application;
using ShopPulse.Contracts;
using ShopPulse.Domain;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShopPulse.Infrastructure;

/// <summary>Port des comptes côté Web, via l'API (docs/41). L'inscription est
/// publique ; la gestion (liste, activation, rôle) porte le jeton de
/// l'administrateur via le client « api » (AccessTokenHandler).</summary>
public sealed class UserAccountApiClient(IHttpClientFactory factory)
       : IAccountRegistrationService, IUserAdminService
{
       public async Task<RegistrationResult> RegisterAsync(
              string username, string email, string password,
              string firstName, string lastName, CancellationToken ct = default)
       {
              var response = await factory.CreateClient("api").PostAsJsonAsync(
                     "api/account/register",
                     new RegisterAccountRequest(username, email, password, firstName, lastName), ct);
              return response.StatusCode switch
              {
                     HttpStatusCode.Created => new RegistrationResult.Ok(),
                     HttpStatusCode.Conflict =>
                            new RegistrationResult.Invalid(await ReadErrorAsync(response, ct)),
                     HttpStatusCode.BadRequest =>
                            new RegistrationResult.Invalid(await ReadErrorAsync(response, ct)),
                     _ => new RegistrationResult.Failed(
                            $"Erreur inattendue de l'API ({(int)response.StatusCode})."),
              };
       }

       public async Task<ProfileResult> UpdateProfileAsync(
              string firstName, string lastName, string email, CancellationToken ct = default)
       {
              var response = await factory.CreateClient("api").PutAsJsonAsync(
                     "api/account/profile", new UpdateProfileRequest(firstName, lastName, email), ct);
              return response.StatusCode switch
              {
                     HttpStatusCode.OK => new ProfileResult.Ok(
                            (await response.Content.ReadFromJsonAsync<JsonElement>(ct))
                                   .GetProperty("emailChanged").GetBoolean()),
                     HttpStatusCode.Conflict or HttpStatusCode.BadRequest =>
                            new ProfileResult.Invalid(await ReadErrorAsync(response, ct)),
                     _ => new ProfileResult.Failed(
                            $"Erreur inattendue de l'API ({(int)response.StatusCode})."),
              };
       }

       public async Task<IReadOnlyList<AdminUserAccount>> ListAsync(
              string? search, int first = 0, int max = 50, CancellationToken ct = default)
       {
              var url = $"api/admin/users?first={first}&max={max}"
                     + (string.IsNullOrWhiteSpace(search) ? "" : $"&search={Uri.EscapeDataString(search)}");
              return await factory.CreateClient("api").GetFromJsonAsync<List<AdminUserAccount>>(url, ct) ?? [];
       }

       public async Task<bool> SetEnabledAsync(string userId, bool enabled, CancellationToken ct = default)
       {
              var response = await factory.CreateClient("api").PutAsJsonAsync(
                     $"api/admin/users/{userId}/enabled", new SetUserEnabledRequest(enabled), ct);
              return response.IsSuccessStatusCode;
       }

       public async Task<bool> SetStockManagerAsync(string userId, bool granted, CancellationToken ct = default)
       {
              var response = await factory.CreateClient("api").PutAsJsonAsync(
                     $"api/admin/users/{userId}/stock-manager", new SetStockManagerRequest(granted), ct);
              return response.IsSuccessStatusCode;
       }

       private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
       {
              try
              {
                     var payload = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ct);
                     return payload is not null && payload.TryGetValue("error", out var error)
                            ? error : "L'inscription a été refusée.";
              }
              catch (System.Text.Json.JsonException)
              {
                     return "L'inscription a été refusée.";
              }
       }
}
