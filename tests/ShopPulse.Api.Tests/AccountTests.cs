using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShopPulse.Api.Tests;

/// <summary>Comptes clients (docs/41) : inscription publique via l'API (création
/// Keycloak Admin API + email de vérification Mailpit), validations et conflits,
/// gestion back-office (liste/recherche, activation, rôle stock-manager) réservée
/// au rôle, désactivation = refus du grant. Prérequis : Keycloak + Mailpit de dev.
/// Le pseudo est unique par run pour ne pas dépendre de l'état du realm.</summary>
[Collection("api")]
public class AccountTests(ApiFactory factory)
{
       private HttpClient Client() => factory.CreateClient();

       private static async Task<string> TokenAsync(string user, string password)
       {
              using var http = new HttpClient();   // vrai réseau pour Keycloak (voir ApiFactory)
              var response = await http.PostAsync(
                     "http://localhost:8080/realms/shoppulse/protocol/openid-connect/token",
                     new FormUrlEncodedContent(new Dictionary<string, string>
                     {
                            ["grant_type"] = "password",
                            ["client_id"] = "shoppulse-web",
                            ["client_secret"] = "dev-secret-shoppulse",
                            ["username"] = user,
                            ["password"] = password,
                            ["scope"] = "openid",
                     }));
              response.EnsureSuccessStatusCode();
              var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
              return payload.GetProperty("access_token").GetString()!;
       }

       private static HttpRequestMessage Authed(HttpMethod method, string url, string token, object? body = null)
       {
              var request = new HttpRequestMessage(method, url);
              request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
              if (body is not null) request.Content = JsonContent.Create(body);
              return request;
       }

       /// <summary>Simule le clic sur le lien de vérification : l'action est retirée
       /// et l'email marqué vérifié. Appel Admin API Keycloak avec le compte master
       /// de DEV (admin/admin) — setup de test uniquement, hors du code livré.</summary>
       private static async Task VerifierEmailAsync(string userId)
       {
              using var http = new HttpClient();
              var master = await http.PostAsync(
                     "http://localhost:8080/realms/master/protocol/openid-connect/token",
                     new FormUrlEncodedContent(new Dictionary<string, string>
                     {
                            ["grant_type"] = "password", ["client_id"] = "admin-cli",
                            ["username"] = "admin", ["password"] = "admin",
                     }));
              master.EnsureSuccessStatusCode();
              var token = (await master.Content.ReadFromJsonAsync<JsonElement>())
                     .GetProperty("access_token").GetString()!;

              var miseAJour = new HttpRequestMessage(HttpMethod.Put,
                     $"http://localhost:8080/admin/realms/shoppulse/users/{userId}")
              {
                     Content = JsonContent.Create(new { emailVerified = true, requiredActions = Array.Empty<string>() }),
              };
              miseAJour.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
              var response = await http.SendAsync(miseAJour);
              response.EnsureSuccessStatusCode();
       }

       [Fact]
       public async Task Comptes_inscription_verification_et_gestion_admin()
       {
              var http = Client();
              var username = "client-" + Guid.NewGuid().ToString("N")[..8];
              const string password = "motdepasse123";
              var email = $"{username}@example.fr";

              // 1. Inscription publique : 201 + email de vérification capté par Mailpit.
              var response = await http.PostAsJsonAsync("api/account/register",
                     new { username, email, password, firstName = "Nouveau", lastName = "Client" });
              if (response.StatusCode != HttpStatusCode.Created)
                     Assert.Fail(await response.Content.ReadAsStringAsync());
              Assert.Equal(HttpStatusCode.Created, response.StatusCode);

              using var mailpit = new HttpClient();
              var latest = await mailpit.GetFromJsonAsync<JsonElement>("http://localhost:8025/api/v1/message/latest");
              Assert.Equal(email, latest.GetProperty("To").EnumerateArray().First()
                     .GetProperty("Address").GetString());

              // 2. Validations : mot de passe court, email invalide, pseudo court.
              response = await http.PostAsJsonAsync("api/account/register",
                     new { username = "autre-" + Guid.NewGuid().ToString("N")[..6], email = "a@b.fr", password = "court", firstName = "A", lastName = "B" });
              Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
              response = await http.PostAsJsonAsync("api/account/register",
                     new { username = "autre-" + Guid.NewGuid().ToString("N")[..6], email = "pas-un-email", password, firstName = "A", lastName = "B" });
              Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
              response = await http.PostAsJsonAsync("api/account/register",
                     new { username = "ab", email = "a@b.fr", password, firstName = "A", lastName = "B" });
              Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

              // 3. Conflits : pseudo pris, email pris (409 propres).
              response = await http.PostAsJsonAsync("api/account/register",
                     new { username, email = "autre@example.fr", password, firstName = "A", lastName = "B" });
              Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
              response = await http.PostAsJsonAsync("api/account/register",
                     new { username = "autre-" + Guid.NewGuid().ToString("N")[..6], email, password, firstName = "A", lastName = "B" });
              Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

              // 4. Vérification OBLIGATOIRE effective : le grant est refusé tant que
              //    l'email n'est pas vérifié ("Account is not fully set up"). La suite
              //    simule le clic sur le lien de l'email via l'Admin API (setup de test).
              using var deniedPreVerify = await new HttpClient().PostAsync(
                     "http://localhost:8080/realms/shoppulse/protocol/openid-connect/token",
                     new FormUrlEncodedContent(new Dictionary<string, string>
                     {
                            ["grant_type"] = "password", ["client_id"] = "shoppulse-web",
                            ["client_secret"] = "dev-secret-shoppulse",
                            ["username"] = username, ["password"] = password, ["scope"] = "openid",
                     }));
              Assert.Equal(HttpStatusCode.BadRequest, deniedPreVerify.StatusCode);

              // L'id du compte (via le back-office, avant vérification) pour simuler le clic.
              var adminToken = await TokenAsync("demo", "demo1234");
              var list = await http.SendAsync(Authed(HttpMethod.Get,
                     $"api/admin/users?search={username}", adminToken));
              list.EnsureSuccessStatusCode();
              var accounts = await list.Content.ReadFromJsonAsync<List<JsonElement>>();
              var account = accounts!.Single(a => a.GetProperty("username").GetString() == username);
              var id = account.GetProperty("id").GetString()!;
              Assert.False(account.GetProperty("emailVerified").GetBoolean());

              await VerifierEmailAsync(id);   // = l'utilisateur a cliqué le lien
              var userToken = await TokenAsync(username, password);

              // 5. Après vérification : la liste reflète emailVerified.
              list = await http.SendAsync(Authed(HttpMethod.Get,
                     $"api/admin/users?search={username}", adminToken));
              var apres = (await list.Content.ReadFromJsonAsync<List<JsonElement>>())!
                     .Single(a => a.GetProperty("username").GetString() == username);
              Assert.True(apres.GetProperty("emailVerified").GetBoolean());
              Assert.True(apres.GetProperty("enabled").GetBoolean());
              Assert.False(apres.GetProperty("stockManager").GetBoolean());

              // Attribution du rôle stock-manager : visible dans la liste ET dans un nouveau jeton.
              response = await http.SendAsync(Authed(HttpMethod.Put,
                     $"api/admin/users/{id}/stock-manager", adminToken, new { granted = true }));
              Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
              var roledToken = await TokenAsync(username, password);
              var payload = System.Text.Encoding.UTF8.GetString(
                     Microsoft.IdentityModel.Tokens.Base64UrlEncoder.DecodeBytes(roledToken.Split('.')[1]));
              Assert.Contains("stock-manager", payload);

              // 6. Désactivation : le grant du compte est refusé ; réactivation : OK.
              response = await http.SendAsync(Authed(HttpMethod.Put,
                     $"api/admin/users/{id}/enabled", adminToken, new { enabled = false }));
              Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
              using var denied = await new HttpClient().PostAsync(
                     "http://localhost:8080/realms/shoppulse/protocol/openid-connect/token",
                     new FormUrlEncodedContent(new Dictionary<string, string>
                     {
                            ["grant_type"] = "password", ["client_id"] = "shoppulse-web",
                            ["client_secret"] = "dev-secret-shoppulse",
                            ["username"] = username, ["password"] = password, ["scope"] = "openid",
                     }));
              Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);   // compte désactivé

              response = await http.SendAsync(Authed(HttpMethod.Put,
                     $"api/admin/users/{id}/enabled", adminToken, new { enabled = true }));
              Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
              await TokenAsync(username, password);   // à nouveau authentifiable

              // 7. Un client simple n'a pas le droit de gestion (403).
              response = await http.SendAsync(Authed(HttpMethod.Get, "api/admin/users", userToken));
              Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

              // 8. Hygiène : retrait du rôle + désactivation du compte de test.
              await http.SendAsync(Authed(HttpMethod.Put,
                     $"api/admin/users/{id}/stock-manager", adminToken, new { granted = false }));
              await http.SendAsync(Authed(HttpMethod.Put,
                     $"api/admin/users/{id}/enabled", adminToken, new { enabled = false }));
       }

       [Fact]
       public async Task Profil_modification_et_email_a_reverifier()
       {
              var http = Client();
              var username = "profil-" + Guid.NewGuid().ToString("N")[..8];
              const string password = "motdepasse123";
              var email = $"{username}@example.fr";

              // Compte créé + vérifié (comme AccountTests : la vérification elle-même
              // est simulée par l'Admin API master — setup de test).
              var response = await http.PostAsJsonAsync("api/account/register",
                     new { username, email, password, firstName = "Profil", lastName = "Test" });
              Assert.Equal(HttpStatusCode.Created, response.StatusCode);
              var adminToken = await TokenAsync("demo", "demo1234");
              var list = await http.SendAsync(Authed(HttpMethod.Get,
                     $"api/admin/users?search={username}", adminToken));
              var id = (await list.Content.ReadFromJsonAsync<List<JsonElement>>())!
                     .Single(a => a.GetProperty("username").GetString() == username)
                     .GetProperty("id").GetString()!;
              await VerifierEmailAsync(id);
              var userToken = await TokenAsync(username, password);

              // 1. Mise à jour des noms SEULS (même email) : pas de re-vérification,
              //    et — critique — la mise à jour partielle ne désactive PAS le compte.
              response = await http.SendAsync(Authed(HttpMethod.Put, "api/account/profile",
                     userToken, new { firstName = "Nouveau", lastName = "Nom", email }));
              Assert.Equal(HttpStatusCode.OK, response.StatusCode);
              var ok = await response.Content.ReadFromJsonAsync<JsonElement>();
              Assert.False(ok.GetProperty("emailChanged").GetBoolean());
              await TokenAsync(username, password);   // toujours authentifiable

              list = await http.SendAsync(Authed(HttpMethod.Get,
                     $"api/admin/users?search={username}", adminToken));
              var apres = (await list.Content.ReadFromJsonAsync<List<JsonElement>>())!
                     .Single(a => a.GetProperty("username").GetString() == username);
              Assert.True(apres.GetProperty("enabled").GetBoolean());

              // 2. Changement d'email : emailChanged=true, nouvel email de vérification,
              //    et le grant est REFUSÉ jusqu'à la nouvelle vérification.
              var newEmail = $"nouveau-{username}@example.fr";
              response = await http.SendAsync(Authed(HttpMethod.Put, "api/account/profile",
                     userToken, new { firstName = "Nouveau", lastName = "Nom", email = newEmail }));
              Assert.Equal(HttpStatusCode.OK, response.StatusCode);
              Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>())
                     .GetProperty("emailChanged").GetBoolean());

              using var mailpit = new HttpClient();
              var dernier = await mailpit.GetFromJsonAsync<JsonElement>("http://localhost:8025/api/v1/message/latest");
              Assert.Equal(newEmail, dernier.GetProperty("To").EnumerateArray().First()
                     .GetProperty("Address").GetString());

              using var denied = await new HttpClient().PostAsync(
                     "http://localhost:8080/realms/shoppulse/protocol/openid-connect/token",
                     new FormUrlEncodedContent(new Dictionary<string, string>
                     {
                            ["grant_type"] = "password", ["client_id"] = "shoppulse-web",
                            ["client_secret"] = "dev-secret-shoppulse",
                            ["username"] = username, ["password"] = password, ["scope"] = "openid",
                     }));
              Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);

              // 3. Conflit : email déjà pris par un autre compte.
              response = await http.SendAsync(Authed(HttpMethod.Put, "api/account/profile",
                     userToken, new { firstName = "Nouveau", lastName = "Nom", email = "client@shoppulse.local" }));
              Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

              // 4. Validation : prénom vide refusé.
              response = await http.SendAsync(Authed(HttpMethod.Put, "api/account/profile",
                     userToken, new { firstName = " ", lastName = "Nom", email = newEmail }));
              Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

              // 5. Hygiène : désactivation du compte de test.
              await http.SendAsync(Authed(HttpMethod.Put,
                     $"api/admin/users/{id}/enabled", adminToken, new { enabled = false }));
       }
}
