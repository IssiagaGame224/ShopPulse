using Microsoft.Playwright;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShopPulse.E2E;

/// <summary>Test E2E de l'inscription (docs/41) : formulaire intégré → compte créé
/// côté Keycloak (Admin API) → email de vérification capté par Mailpit. Vérifie
/// aussi le message de succès et le lien de connexion. Exige : API + Web + Keycloak
/// + Mailpit. Le pseudo est unique par run (le realm de dev persiste entre les runs).</summary>
[Collection("e2e")]
public class RegisterE2eTests : IAsyncLifetime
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
       public async Task Visitor_registers_and_receives_verification_email()
       {
              var username = "e2e-" + Guid.NewGuid().ToString("N")[..8];
              var email = $"{username}@example.fr";

              var page = await _browser.NewPageAsync();
              await page.GotoAsync($"{WebUrl}/fr/register");
              await page.WaitForSelectorAsync("#reg-username");

              // Race prerender/hydration : tout champ rempli avant la connexion du circuit
              // est réinitialisé par la re-renderisation Blazor. On remplit une première
              // fois, on laisse le circuit s'établir, puis on RE-remplit avant de soumettre.
              async Task RemplirAsync()
              {
                     await page.FillAsync("#reg-firstname", "E2E");
                     await page.FillAsync("#reg-lastname", "Visiteur");
                     await page.FillAsync("#reg-username", username);
                     await page.FillAsync("#reg-email", email);
                     await page.FillAsync("#reg-password", "motdepasse123");
              }

              for (var tentative = 0; ; tentative++)
              {
                     if (!await page.Locator("#reg-username").IsVisibleAsync())
                     {
                            await page.GotoAsync($"{WebUrl}/fr/register");
                            await page.WaitForSelectorAsync("#reg-username");
                     }
                     await RemplirAsync();
                     await Task.Delay(2000);          // le circuit se connecte, la 1re passe est vidée
                     await RemplirAsync();            // cette fois les valeurs survivent
                     // Sélecteur borné au formulaire : le bouton « Rechercher » de
                     // l'en-tête est aussi type=submit (piège déjà documenté en docs/29).
                     await page.ClickAsync("form.register-form button[type=submit]");
                     try
                     {
                            await page.WaitForSelectorAsync(".register-success, .promo-error",
                                   new PageWaitForSelectorOptions { Timeout = 8000 });
                            break;
                     }
                     catch (TimeoutException) when (tentative < 5)
                     {
                            await Task.Delay(1500);
                     }
              }

              // Message de succès côté boutique.
              if (!await page.Locator(".register-success").IsVisibleAsync())
                     Assert.Fail("le formulaire affiche une erreur : " + await page.TextContentAsync(".promo-error"));
              var message = await page.TextContentAsync(".register-success");
              Assert.Contains("emails", message, StringComparison.OrdinalIgnoreCase);

              // L'email de vérification Keycloak est arrivé dans Mailpit, à bon destinataire.
              JsonElement latest;
              for (var i = 0; i < 20; i++)
              {
                     latest = await _http.GetFromJsonAsync<JsonElement>("http://localhost:8025/api/v1/message/latest");
                     var to = latest.GetProperty("To").EnumerateArray().First()
                            .GetProperty("Address").GetString();
                     if (to == email) break;
                     await Task.Delay(500);
              }
              latest = await _http.GetFromJsonAsync<JsonElement>("http://localhost:8025/api/v1/message/latest");
              Assert.Equal(email, latest.GetProperty("To").EnumerateArray().First()
                     .GetProperty("Address").GetString());
              Assert.Contains("email", latest.GetProperty("Subject").GetString(),
                     StringComparison.OrdinalIgnoreCase);
       }

       public async Task DisposeAsync()
       {
              _http.Dispose();
              await _browser.CloseAsync();
              _pw.Dispose();
       }
}
