using Microsoft.Playwright;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShopPulse.E2E;

/// <summary>Test E2E du mot de passe oublié (docs/42) : le flux est natif Keycloak
/// (resetPasswordAllowed) — depuis la page de connexion, « Forgot your password? »,
/// saisie du pseudo, email de réinitialisation capté par Mailpit. Un utilisateur
/// JETABLE est créé puis supprimé via l'Admin API master de dev (jamais demo/client :
/// leur mot de passe est utilisé par les autres tests).</summary>
[Collection("e2e")]
public class ForgotPasswordE2eTests : IAsyncLifetime
{
       private static readonly string WebUrl =
              Environment.GetEnvironmentVariable("SHOPPULSE_WEBURL") ?? "http://localhost:5026";

       private IPlaywright _pw = default!;
       private IBrowser _browser = default!;
       private readonly HttpClient _http = new();

       public async Task InitializeAsync()
       {
              _pw = await Playwright.CreateAsync();
              _browser = await _pw.Chromium.LaunchAsync();
       }

       [Fact]
       public async Task Visitor_requests_password_reset_and_receives_email()
       {
              var username = "reset-" + Guid.NewGuid().ToString("N")[..8];
              var email = $"{username}@example.fr";
              var userId = await CreerUtilisateurJetableAsync(username, email);

              try
              {
                     var page = await _browser.NewPageAsync();
                     await page.GotoAsync($"{WebUrl}/fr/login");
                     // Redirection vers Keycloak : la page de connexion native.
                     await page.WaitForSelectorAsync("#username");

                     // Sélecteur par href (robuste à la langue/le thème du realm) :
                     // le libellé varie (« Forgot Password? », traductions…).
                     await page.ClickAsync("a[href*='reset-credentials']");
                     await page.WaitForSelectorAsync("#username");   // formulaire de réinitialisation
                     await page.FillAsync("#username", username);
                     await page.ClickAsync("input[type=submit], button[type=submit]");

                     // Email de réinitialisation capté par Mailpit, à bon destinataire.
                     for (var i = 0; i < 20; i++)
                     {
                            var latest = await _http.GetFromJsonAsync<JsonElement>(
                                   "http://localhost:8025/api/v1/message/latest");
                            var to = latest.GetProperty("To").EnumerateArray().First()
                                   .GetProperty("Address").GetString();
                            if (to == email)
                            {
                                   Assert.Contains("password", latest.GetProperty("Subject").GetString(),
                                          StringComparison.OrdinalIgnoreCase);
                                   return;
                            }
                            await Task.Delay(500);
                     }
                     Assert.Fail("aucun email de réinitialisation reçu dans Mailpit");
              }
              finally
              {
                     await SupprimerUtilisateurAsync(userId);
              }
       }

       // ---- Setup/teardown via l'Admin API master de DEV (admin/admin) ----

       private async Task<string> CreerUtilisateurJetableAsync(string username, string email)
       {
              var token = await MasterTokenAsync();
              var creation = new HttpRequestMessage(HttpMethod.Post,
                     "http://localhost:8080/admin/realms/shoppulse/users")
              {
                     Content = JsonContent.Create(new
                     {
                            username, email, enabled = true, emailVerified = true,
                            firstName = "Reset", lastName = "Test",
                            credentials = new[] { new { type = "password", value = "motdepasse123", temporary = false } },
                     }),
              };
              creation.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
              var response = await _http.SendAsync(creation);
              response.EnsureSuccessStatusCode();
              return response.Headers.Location!.ToString().TrimEnd('/').Split('/').Last();
       }

       private async Task SupprimerUtilisateurAsync(string userId)
       {
              var token = await MasterTokenAsync();
              var suppression = new HttpRequestMessage(HttpMethod.Delete,
                     $"http://localhost:8080/admin/realms/shoppulse/users/{userId}");
              suppression.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
              await _http.SendAsync(suppression);
       }

       private async Task<string> MasterTokenAsync()
       {
              var response = await _http.PostAsync(
                     "http://localhost:8080/realms/master/protocol/openid-connect/token",
                     new FormUrlEncodedContent(new Dictionary<string, string>
                     {
                            ["grant_type"] = "password", ["client_id"] = "admin-cli",
                            ["username"] = "admin", ["password"] = "admin",
                     }));
              response.EnsureSuccessStatusCode();
              return (await response.Content.ReadFromJsonAsync<JsonElement>())
                     .GetProperty("access_token").GetString()!;
       }

       public async Task DisposeAsync()
       {
              _http.Dispose();
              await _browser.CloseAsync();
              _pw.Dispose();
       }
}
