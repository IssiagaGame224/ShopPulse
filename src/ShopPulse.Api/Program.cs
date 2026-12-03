using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using ShopPulse.Api;
using ShopPulse.Api.Hubs;
using ShopPulse.Api.Metrics;
using ShopPulse.Contracts;
using ShopPulse.Domain;
using ShopPulse.Infrastructure;
using ShopPulse.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Timeouts;   // .NET 10 : RequestTimeoutPolicy a déménagé (était dans Microsoft.AspNetCore.Http en .NET 8)
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Observabilité : logs structurés Serilog (niveaux depuis la configuration,
// enrichis du nom d'application ; TraceId ajouté par requête via UseSerilogRequestLogging).
builder.Host.UseSerilog((ctx, cfg) => cfg
       .ReadFrom.Configuration(ctx.Configuration)
       .Enrich.FromLogContext()
       .Enrich.WithProperty("Application", "ShopPulse.Api")
       .WriteTo.Console(outputTemplate:
              "[{Timestamp:HH:mm:ss} {Level:u3}] [{Application}] {Message:lj}{NewLine}{Exception}"));

// Health checks : la base ET l'IdP doivent répondre pour que l'API soit « Healthy ».
// La chaîne de connexion est résolue PARESSEUSEMENT (via IServiceProvider) : lue ici
// directement, elle ignorerait les surcharges de configuration appliquées au Build()
// — ex. la base Testcontainers des tests d'intégration (docs/27).
builder.Services.AddHealthChecks()
       .AddNpgSql(sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("ShopPulse")!,
              name: "postgresql")
       .AddUrlGroup(
              new Uri($"{builder.Configuration["Oidc:Authority"]}/.well-known/openid-configuration"),
              name: "keycloak");

// Métriques OpenTelemetry : requêtes HTTP entrantes/sortantes, exposées au format
// Prometheus sur /metrics (à protéger par le réseau en production).
// Traces distribuées (docs/25) : Web → API → PostgreSQL dans une même trace, exportées
// en OTLP vers un collecteur (Jaeger) UNIQUEMENT si un endpoint est configuré
// (OTEL_EXPORTER_OTLP_ENDPOINT) — sinon aucun export, aucune erreur de connexion.
builder.Services.AddOpenTelemetry()
       .ConfigureResource(r => r.AddService("ShopPulse.Api"))
       .WithMetrics(m => m
              .AddAspNetCoreInstrumentation()
              .AddHttpClientInstrumentation()
              .AddMeter("ShopPulse.Api.Metrics")   // jauges métier (docs/34 : stock bas)
              .AddPrometheusExporter())
       .WithTracing(t =>
       {
              t.AddAspNetCoreInstrumentation()
               .AddHttpClientInstrumentation()
               .AddSource("Npgsql");          // spans des requêtes SQL (ActivitySource intégré à Npgsql)
              if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is not null)
                     t.AddOtlpExporter();     // lit OTEL_EXPORTER_OTLP_ENDPOINT (gRPC, 4317)
       });

builder.Services.AddSingleton<StockMetrics>();

// Persistance : PostgreSQL via EF Core (phase « vraie boutique », remplace l'in-memory).
// Chaîne de connexion : appsettings.Development.json en local, ConnectionStrings__ShopPulse
// (variable d'environnement) en conteneur/production — jamais de secret dans le dépôt.
builder.Services.AddDbContext<ShopPulseDbContext>(o =>
       o.UseNpgsql(builder.Configuration.GetConnectionString("ShopPulse")));

// Cache serveur (décorateur, module 2) devant la lecture EF ; l'invalidation se fait
// par tag "catalog" à chaque écriture (règle d'or : toute promesse d'invalidation).
builder.Services.AddScoped<EfProductService>();
builder.Services.AddScoped<ShopPulse.Application.IProductService>(sp =>
       new CachedProductService(sp.GetRequiredService<EfProductService>(), sp.GetRequiredService<HybridCache>()));
builder.Services.AddHybridCache();

// Commandes (phase 3) : création transactionnelle + email de confirmation (Mailpit en dev).
builder.Services.AddScoped<EfOrderService>();
builder.Services.AddScoped<ShopPulse.Application.IOrderPlacer>(sp => sp.GetRequiredService<EfOrderService>());
builder.Services.AddScoped<ShopPulse.Application.IOrderAdmin>(sp => sp.GetRequiredService<EfOrderService>());
builder.Services.AddScoped<EfReviewService>();
builder.Services.AddScoped<EfPromoService>();
builder.Services.AddScoped<KeycloakAdminService>();   // comptes : inscription + gestion (docs/41)
builder.Services.AddHttpClient();                     // factory requis par KeycloakAdminService
builder.Services.AddSingleton<ShopPulse.Application.IOrderEmailSender, SmtpOrderEmailSender>();
// Paramètres commerciaux (livraison, TVA) : source unique lue par l'API et exposée au Web.
builder.Services.AddSingleton<ShopPulse.Application.IStoreConfigProvider, StoreConfigProvider>();
// Outbox : les emails transactionnels sont écrits en base dans la transaction métier,
// puis envoyés de façon asynchrone par ce worker (jamais perdus si le SMTP est en panne).
builder.Services.AddHostedService<OutboxWorker>();

// Paiement (phase 6) : Stripe si les clés sont configurées (user-secrets / env),
// sinon simulateur de dev — la boucle complète reste testable sans compte Stripe.
if (!string.IsNullOrEmpty(builder.Configuration["Stripe:SecretKey"]))
{
       builder.Services.AddSingleton<ShopPulse.Application.IPaymentGateway>(sp =>
              new StripePaymentGateway(
                     builder.Configuration["Stripe:SecretKey"]!,
                     builder.Configuration["Stripe:PublishableKey"]!,
                     builder.Configuration["Stripe:WebhookSecret"]!));
}
else
{
       builder.Services.AddSingleton<ShopPulse.Application.IPaymentGateway, FakePaymentGateway>();
}
// Énumérations en clair dans le JSON ("Pending" plutôt que 0) : API lisible par des humains.
builder.Services.ConfigureHttpJsonOptions(o =>
       o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

// Temps réel.
builder.Services.AddSignalR();
builder.Services.AddSingleton<IStockPublisher, StockPublisher>();

// Erreurs : Problem Details (RFC 9457).
builder.Services.AddProblemDetails();

// Comptes clients (phase 4) : l'API valide les jetons d'accès Keycloak (JWT bearer).
// Les endpoints publics restent anonymes ; les endpoints « compte » exigent un jeton.
builder.Services.AddAuthentication(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
       .AddJwtBearer(o =>
       {
              o.Authority = builder.Configuration["Oidc:Authority"];
              o.RequireHttpsMetadata = builder.Configuration.GetValue("Oidc:RequireHttpsMetadata",
                     !builder.Environment.IsDevelopment());
              // DNS split-horizon (conteneurs) : métadonnées internes, émetteur public.
              if (builder.Configuration["Oidc:ValidIssuer"] is { } validIssuer)
                     o.TokenValidationParameters.ValidIssuer = validIssuer;
              // Limite (dev) : le realm n'a pas d'audience dédiée pour l'API — à configurer
              // en production (client scope « audience » Keycloak + ValidateAudience=true).
              o.TokenValidationParameters.ValidateAudience = false;
              // Piège : par défaut JwtBearer RENOMME les claims ("sub" → NameIdentifier,
              // "role" → ClaimTypes.Role) — FindFirst("sub") ne trouverait plus rien.
              o.MapInboundClaims = false;
              o.TokenValidationParameters.NameClaimType = "preferred_username";
              o.TokenValidationParameters.RoleClaimType = "role";
       });
builder.Services.AddAuthorization(o =>
       // Back-office : réservé au rôle realm Keycloak « stock-manager » (claim role du JWT).
       o.AddPolicy("CanManageStock", p => p.RequireRole("stock-manager")));

// Délai maximal des requêtes entrantes (concept Timeouts).
builder.Services.AddRequestTimeouts(o => o.DefaultPolicy = new RequestTimeoutPolicy { Timeout = TimeSpan.FromSeconds(15) });

// Limitation de débit (concept Rate Limits).
builder.Services.AddRateLimiter(o =>
{
       o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
       o.AddPolicy("api", ctx => RateLimitPartition.GetFixedWindowLimiter(
              partitionKey: ctx.User.Identity?.Name ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
              factory: _ => new FixedWindowRateLimiterOptions { PermitLimit = 100, Window = TimeSpan.FromMinutes(1) }));
       o.OnRejected = (ctx, _) =>
       {
              if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                     ctx.HttpContext.Response.Headers.RetryAfter = ((int)retry.TotalSeconds).ToString();
              return ValueTask.CompletedTask;
       };
});

// OpenAPI (génération intégrée .NET 9+).
builder.Services.AddOpenApi();

var app = builder.Build();

// Jauges métier (docs/34) : instanciation forcée — un singleton non résolu ne
// créerait jamais l'instrument et la jauge serait absente de /metrics.
app.Services.GetRequiredService<StockMetrics>();

// Migrations appliquées au démarrage (idempotent) : crée le schéma et le seed au premier
// lancement, y compris dans les conteneurs. Acceptable pour une instance unique ; en
// production multi-instances, préférer un job de migration dédié (bundle EF).
using (var scope = app.Services.CreateScope())
{
       var db = scope.ServiceProvider.GetRequiredService<ShopPulseDbContext>();
       db.Database.Migrate();
}

if (!app.Environment.IsDevelopment())
{
       app.UseExceptionHandler();
       app.UseHsts();
}
app.UseStatusCodePages();
app.UseSerilogRequestLogging(o =>
       o.EnrichDiagnosticContext = (diag, http) => diag.Set("TraceId", http.TraceIdentifier));
app.UseRequestTimeouts();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Sondes : /health/live = le processus répond (aucune dépendance) ;
// /health = disponibilité réelle (base + Keycloak), JSON détaillé.
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
       Predicate = _ => false,
});
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
       ResponseWriter = WriteHealthJson,
});
app.MapPrometheusScrapingEndpoint();   // /metrics (format Prometheus)

if (app.Environment.IsDevelopment())
       app.MapOpenApi();                                   // /openapi/v1.json

app.MapHub<StockHub>("/hubs/stock");

var api = app.MapGroup("/api").RequireRateLimiting("api");

api.MapGet("/products", async (ShopPulse.Application.IProductService s, HttpContext ctx, CancellationToken ct) =>
{
       // Cachable : le navigateur 1 min, un éventuel CDN 5 min (module 5, concept CDN).
       ctx.Response.Headers.CacheControl = "public, max-age=60, s-maxage=300";
       ctx.Response.Headers.Vary = "Accept-Encoding";
       return Results.Ok(await s.GetAllAsync(ct));
})
.WithName("GetProducts")
.Produces<IReadOnlyList<Product>>(StatusCodes.Status200OK);

api.MapGet("/products/{id:int}", async (int id, ShopPulse.Application.IProductService s, HttpContext ctx, CancellationToken ct) =>
{
       var p = await s.GetByIdAsync(id, ct);
       if (p is null) return Results.NotFound();

       var etag = $"\"product-{p.Id}-{p.Stock}\"";
       if (ctx.Request.Headers.IfNoneMatch == etag)
              return Results.StatusCode(StatusCodes.Status304NotModified);   // revalidation

       ctx.Response.Headers.ETag = etag;
       ctx.Response.Headers.CacheControl = "no-cache";
       return Results.Ok(p);
})
.WithName("GetProduct")
.Produces<Product>(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status404NotFound);

// Avis clients (docs/28, pagination docs/36) : lecture publique — agrégat (sur
// TOUS les avis) + page demandée, du plus récent au plus ancien. Les paramètres
// sont bornés côté service (page ≥ 1, pageSize 1..50).
api.MapGet("/products/{id:int}/reviews", async (
              int id, int? page, int? pageSize, EfReviewService reviews, CancellationToken ct) =>
{
       // Lambda = pas de valeur par défaut possible : nullables + repli sur les
       // constantes du service (même règle que la borne, un seul endroit).
       var result = await reviews.GetForProductAsync(
              id, page ?? 1, pageSize ?? EfReviewService.DefaultPageSize, ct);
       return result is null ? Results.NotFound() : Results.Ok(result);
})
.WithName("GetProductReviews")
.Produces<ShopPulse.Domain.ProductReviews>(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status404NotFound);

// Soumission : réservée aux clients connectés. L'auteur est déduit du JETON
// (sub + preferred_username) — jamais du corps de la requête. Un second envoi
// REMPLACE l'avis existant (un avis par client et par produit, garanti aussi
// par la contrainte d'unicité en base).
api.MapPost("/products/{id:int}/reviews", async (int id, UpsertReviewRequest req, HttpContext ctx,
       EfReviewService reviews, HybridCache cache, CancellationToken ct) =>
{
       var userId = ctx.User.FindFirst("sub")?.Value;
       if (userId is null) return (IResult)Results.Unauthorized();
       if (req.Rating is < 1 or > 5)
              return Results.BadRequest(new { error = "La note doit être comprise entre 1 et 5." });
       if (string.IsNullOrWhiteSpace(req.Comment) || req.Comment.Trim().Length > 1000)
              return Results.BadRequest(new { error = "Le commentaire est obligatoire (1000 caractères maximum)." });

       var author = ctx.User.FindFirst("preferred_username")?.Value ?? "client";
       var review = await reviews.UpsertAsync(id, userId, author, req.Rating, req.Comment.Trim(), ct);
       if (review is null) return Results.NotFound();
       await cache.RemoveByTagAsync("catalog", ct);   // la moyenne affichée au catalogue change
       return Results.Ok(review);
})
.WithName("UpsertProductReview")
.RequireAuthorization()
.Produces<ShopPulse.Domain.Review>(StatusCodes.Status200OK)
.Produces(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status404NotFound);

// Inscription publique (docs/41) : le compte est créé dans KEYCLOAK (Admin API,
// service account shoppulse-admin) — la boutique ne stocke aucune identité.
// Vérification d'email OBLIGATOIRE : requiredAction VERIFY_EMAIL imposée à la
// 1re connexion navigateur + email de vérification envoyé à la création.
// Rate limiting global du groupe « api » déjà en place ; la force du mot de
// passe et la anti-bruteforce restent celles du fournisseur d'identité.
api.MapPost("/account/register", async (RegisterAccountRequest req, KeycloakAdminService users, CancellationToken ct) =>
{
       var username = req.Username.Trim();
       var email = req.Email.Trim();
       if (username.Length is < 3 or > 32 || !username.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'))
              return Results.BadRequest(new { error = "Le pseudo doit faire 3 à 32 caractères (lettres, chiffres, - _ . uniquement)." });
       if (!MailAddressOk(email))
              return Results.BadRequest(new { error = "L'adresse email est invalide." });
       if (req.Password.Length < 8)
              return Results.BadRequest(new { error = "Le mot de passe doit contenir au moins 8 caractères." });
       var firstName = req.FirstName.Trim();
       var lastName = req.LastName.Trim();
       if (firstName.Length is 0 or > 100 || lastName.Length is 0 or > 100)
              return Results.BadRequest(new { error = "Le prénom et le nom sont obligatoires (100 caractères maximum)." });

       var (id, error) = await users.CreateUserAsync(username, email, req.Password, firstName, lastName, ct);
       return (id, error) switch
       {
              (not null, _) => Results.Created("/account/register",
                     new { message = "Compte créé — consultez vos emails pour le vérifier avant de vous connecter." }),
              (null, "username") => Results.Conflict(new { error = "Ce pseudo est déjà pris." }),
              (null, "email") => Results.Conflict(new { error = "Cet email est déjà utilisé." }),
              _ => Results.StatusCode(StatusCodes.Status502BadGateway),   // Keycloak injoignable
       };
})
.WithName("RegisterAccount")
.Produces(StatusCodes.Status201Created)
.Produces(StatusCodes.Status400BadRequest)
.Produces(StatusCodes.Status409Conflict)
.Produces(StatusCodes.Status502BadGateway);

// Modification du profil (docs/42) : le client connecté met à jour prénom/nom/email
// (le userId vient du JETON, jamais du corps). Un changement d'email repasse le
// compte en non vérifié : nouvel email de vérification, login refusé entre-temps.
api.MapPut("/account/profile", async (UpdateProfileRequest req, HttpContext ctx,
       KeycloakAdminService users, CancellationToken ct) =>
{
       var userId = ctx.User.FindFirst("sub")?.Value;
       if (userId is null) return (IResult)Results.Unauthorized();

       var firstName = req.FirstName.Trim();
       var lastName = req.LastName.Trim();
       var email = req.Email.Trim();
       if (firstName.Length is 0 or > 100 || lastName.Length is 0 or > 100)
              return Results.BadRequest(new { error = "Le prénom et le nom sont obligatoires (100 caractères maximum)." });
       if (!MailAddressOk(email))
              return Results.BadRequest(new { error = "L'adresse email est invalide." });

       var (_, emailChanged, error) = await users.UpdateProfileAsync(userId, firstName, lastName, email, ct);
       return error switch
       {
              null => Results.Ok(new { emailChanged }),
              "email" => Results.Conflict(new { error = "Cet email est déjà utilisé." }),
              _ => Results.StatusCode(StatusCodes.Status502BadGateway),
       };
})
.WithName("UpdateMyProfile")
.RequireAuthorization()
.Produces(StatusCodes.Status200OK)
.Produces(StatusCodes.Status400BadRequest)
.Produces(StatusCodes.Status409Conflict)
.Produces(StatusCodes.Status502BadGateway);

static bool MailAddressOk(string email)
{
       try { _ = new System.Net.Mail.MailAddress(email); return true; }
       catch (FormatException) { return false; }
}

// Pagination, filtres et tri exécutés en SQL côté serveur : le client ne reçoit que sa page.
api.MapGet("/products/page", async (
       int? skip, int? take, string? search, string? category, string? sort,
       ShopPulse.Application.IProductService s, CancellationToken ct) =>
{
       if (!ShopPulse.Application.ProductSort.IsValid(sort))
              return (IResult)Results.BadRequest(new { error = $"Tri inconnu : « {sort} »." });
       var page = await s.GetPageAsync(Math.Max(0, skip ?? 0), Math.Clamp(take ?? 20, 1, 100),
              search, category, sort, ct);
       return Results.Ok(page);
})
.WithName("GetProductsPage")
.Produces<ShopPulse.Application.PagedResult<Product>>(StatusCodes.Status200OK);

api.MapGet("/categories", async (ShopPulse.Application.IProductService s, HttpContext ctx, CancellationToken ct) =>
{
       ctx.Response.Headers.CacheControl = "public, max-age=300, s-maxage=3600";
       return Results.Ok(await s.GetCategoriesAsync(ct));
})
.WithName("GetCategories")
.Produces<IReadOnlyList<string>>(StatusCodes.Status200OK);

// Paramètres commerciaux publics (livraison, TVA, devise) : le Web affiche le panier
// avec LA MÊME règle que celle appliquée à la création de la commande.
api.MapGet("/store/config", async (ShopPulse.Application.IStoreConfigProvider store,
       HttpContext ctx, CancellationToken ct) =>
{
       ctx.Response.Headers.CacheControl = "public, max-age=300";
       return Results.Ok(await store.GetAsync(ct));
})
.WithName("GetStoreConfig")
.Produces<ShopPulse.Application.StoreConfig>(StatusCodes.Status200OK);

api.MapPost("/stock", async (SetStockRequest req, EfProductService products, IStockPublisher publisher,
       HybridCache cache, CancellationToken ct) =>
{
       if (!await products.SetStockAsync(req.ProductId, req.Stock, ct))
              return (IResult)Results.NotFound();
       await cache.RemoveByTagAsync("catalog", ct);   // l'écriture invalide le cache catalogue
       await publisher.PublishAsync(req.ProductId, req.Stock);
       return Results.NoContent();
})
.WithName("SetStock")
.RequireAuthorization("CanManageStock")   // écriture réservée au back-office (P0)
.Produces(StatusCodes.Status204NoContent)
.ProducesValidationProblem();

// Décrément transactionnel (achat) : l'UPDATE conditionnel garantit le stock >= 0
// même sous concurrence ; 404 si le produit n'existe pas, 409 si le stock est insuffisant.
api.MapPost("/stock/decrement", async (DecrementStockRequest req, EfProductService products,
       IStockPublisher publisher, HybridCache cache, CancellationToken ct) =>
{
       if (req.Quantity <= 0)
              return (IResult)Results.BadRequest(new { error = "La quantité doit être positive." });
       var remaining = await products.TryDecrementStockAsync(req.ProductId, req.Quantity, ct);
       if (remaining is null)
              return (IResult)(await products.ExistsAsync(req.ProductId, ct)
                     ? Results.Conflict(new { error = "Stock insuffisant." })
                     : Results.NotFound());
       await cache.RemoveByTagAsync("catalog", ct);
       await publisher.PublishAsync(req.ProductId, remaining.Value);   // temps réel (module 6)
       return Results.NoContent();
})
.WithName("DecrementStock")
.RequireAuthorization("CanManageStock")   // écriture réservée au back-office (P0)
.Produces(StatusCodes.Status204NoContent)
.Produces(StatusCodes.Status409Conflict)
.ProducesProblem(StatusCodes.Status404NotFound);

// Validation d'un code promo pour l'aperçu panier : SANS consommation — la remise
// est recalculée (et le code consommé) côté serveur à la création de la commande.
api.MapPost("/promo-codes/validate", async (ValidatePromoRequest req, EfPromoService promos,
       CancellationToken ct) =>
{
       if (string.IsNullOrWhiteSpace(req.Code) || req.Subtotal < 0)
              return (IResult)Results.BadRequest(new { error = "Code promo invalide." });
       var promo = await promos.FindUsableAsync(req.Code, ct);
       // Éligibilité au sous-total : règle Domain (docs/37), vérifiée ICI aussi —
       // la validation SANS consommation doit refléter exactement la commande.
       if (promo is not null && !promo.IsEligibleFor(req.Subtotal))
              return Results.BadRequest(new { error =
                     $"Ce code est valable à partir de {promo.MinimumSubtotal:0.00} € d'achat." });
       return promo is null
              ? Results.BadRequest(new { error = "Code promo invalide, expiré ou épuisé." })
              : Results.Ok(new PromoValidationDto(promo.Code, promo.Kind.ToString(), promo.Value,
                     ShopPulse.Domain.PromoDiscount.Compute(promo.Kind, promo.Value, req.Subtotal),
                     promo.MinimumSubtotal));
})
.WithName("ValidatePromoCode")
.Produces<PromoValidationDto>(StatusCodes.Status200OK)
.Produces(StatusCodes.Status400BadRequest);

// Création de commande : prix recalculés serveur, transaction tout-ou-rien, idempotence
// par en-tête Idempotency-Key (rejeu → 200 avec la commande existante, jamais de doublon).
api.MapPost("/orders", async (PlaceOrderRequest req, HttpContext ctx,
       ShopPulse.Application.IOrderPlacer placer, ShopPulse.Application.IOrderEmailSender emails,
       IStockPublisher publisher, HybridCache cache, ILogger<Program> logger, CancellationToken ct) =>
{
       if (string.IsNullOrWhiteSpace(req.Email) || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(req.Email))
              return (IResult)Results.BadRequest(new { error = "Adresse email invalide." });
       if (string.IsNullOrWhiteSpace(req.FullName) || string.IsNullOrWhiteSpace(req.Address)
              || string.IsNullOrWhiteSpace(req.PostalCode))
              return (IResult)Results.BadRequest(new { error = "Adresse de livraison incomplète." });

       var key = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault() ?? Guid.NewGuid().ToString("N");
       // Client connecté ? Le sub du jeton lie la commande au compte (jamais fourni par le client).
       var userId = ctx.User.FindFirst("sub")?.Value;
       var placement = await placer.PlaceOrderAsync(new(req.Email, req.FullName, req.Address, req.PostalCode,
              [.. req.Lines.Select(l => new ShopPulse.Application.CartLineRequest(l.ProductId, l.Quantity))],
              key, userId, req.PromoCode), ct);

       switch (placement.Status)
       {
              case ShopPulse.Application.OrderPlacementStatus.Created:
                     await cache.RemoveByTagAsync("catalog", ct);
                     foreach (var (productId, newStock) in placement.StockUpdates)
                            await publisher.PublishAsync(productId, newStock);
                     // L'email de confirmation part via l'Outbox (écrit dans la transaction
                     // de la commande, envoyé par le worker — jamais perdu).
                     return Results.Created($"/api/orders/{placement.Order!.Id}", placement.Order);
              case ShopPulse.Application.OrderPlacementStatus.Replayed:
                     return Results.Ok(placement.Order);
              case ShopPulse.Application.OrderPlacementStatus.StockConflict:
                     return Results.Conflict(new { error = placement.Message });
              case ShopPulse.Application.OrderPlacementStatus.Invalid:
                     return Results.BadRequest(new { error = placement.Message });
              default:
                     return Results.Problem(placement.Message);
       }
})
.WithName("PlaceOrder")
.Produces<Order>(StatusCodes.Status201Created)
.Produces<Order>(StatusCodes.Status200OK)
.Produces(StatusCodes.Status409Conflict)
.ProducesValidationProblem();

// Historique du client connecté (pages « Mon compte ») : exige un jeton bearer.
api.MapGet("/orders/me", async (HttpContext ctx, EfOrderService orders, CancellationToken ct) =>
{
       var userId = ctx.User.FindFirst("sub")?.Value;
       return userId is null
              ? Results.Unauthorized()
              : Results.Ok(await orders.GetForUserAsync(userId, ct));
})
.WithName("GetMyOrders")
.RequireAuthorization()
.Produces<IReadOnlyList<Order>>(StatusCodes.Status200OK);

// Consultation par identifiant. Contrôle d'accès (phase 4) :
// — commande liée à un compte → réservée à CE compte ; 404 (et non 403) sinon,
//   pour ne pas révéler l'existence de la commande ;
// — commande invitée (UserId nul) → accessible par lien (Guid v7 non devinable).
// Limite : un lien de suivi invité signé (id + email) serait la version durcie.
api.MapGet("/orders/{id:guid}", async (Guid id, HttpContext ctx, EfOrderService orders, CancellationToken ct) =>
{
       if (await orders.FindByIdAsync(id, ct) is not { } order)
              return Results.NotFound();
       if (order.UserId is not null && order.UserId != ctx.User.FindFirst("sub")?.Value)
              return Results.NotFound();
       return Results.Ok(order);
})
.WithName("GetOrder")
.Produces<Order>(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status404NotFound);

// Suivi invité : lien signé HMAC envoyé dans l'email de confirmation — pas de session,
// pas d'énumération (signature en temps constant, 404 sinon).
api.MapGet("/orders/{id:guid}/track", async (Guid id, string? sig, HttpContext ctx,
       EfOrderService orders, CancellationToken ct) =>
{
       var key = ctx.RequestServices.GetRequiredService<IConfiguration>()["Store:TrackingKey"]
              ?? OrderTracking.DefaultDevKey;
       if (!OrderTracking.Validate(id, sig, key))
              return (IResult)Results.NotFound();
       return await orders.FindByIdAsync(id, ct) is { } order
              ? Results.Ok(order)
              : Results.NotFound();
})
.WithName("TrackOrder")
.Produces<Order>(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status404NotFound);

// ---- Paiement (phase 6) ----

// Session de paiement d'une commande en attente : le montant vient de la commande
// persistée (recalculé serveur), l'idempotence Stripe = id de commande.
api.MapPost("/orders/{id:guid}/payment", async (Guid id, HttpContext ctx,
       EfOrderService orders, ShopPulse.Application.IPaymentGateway gateway, CancellationToken ct) =>
{
       if (await orders.FindByIdAsync(id, ct) is not { } order)
              return (IResult)Results.NotFound();
       // Même règle d'accès que GET /orders/{id} : commande liée → son compte uniquement.
       if (order.UserId is not null && order.UserId != ctx.User.FindFirst("sub")?.Value)
              return (IResult)Results.NotFound();
       if (order.Status != OrderStatus.Pending)
              return (IResult)Results.Conflict(new { error = "Cette commande n'attend plus de paiement." });

       var session = await gateway.CreatePaymentAsync(order, ct);
       await orders.SetPaymentIntentAsync(id, session.PaymentIntentId, ct);
       return Results.Ok(new PaymentSessionDto(
              session.PaymentIntentId, session.ClientSecret, session.PublishableKey, session.Live));
})
.WithName("CreatePaymentSession")
.Produces<PaymentSessionDto>(StatusCodes.Status200OK)
.Produces(StatusCodes.Status409Conflict)
.ProducesProblem(StatusCodes.Status404NotFound);

// Webhook Stripe : SEULE source de vérité du paiement (jamais le retour navigateur).
// La signature est validée par le gateway ; la transition Pending → Paid est idempotente.
api.MapPost("/webhooks/stripe", async (HttpContext ctx,
       ShopPulse.Application.IPaymentGateway gateway, EfOrderService orders,
       ShopPulse.Application.IOrderEmailSender emails, ILogger<Program> logger, CancellationToken ct) =>
{
       using var reader = new StreamReader(ctx.Request.Body);
       var payload = await reader.ReadToEndAsync(ct);

       Guid? orderId;
       try
       {
              orderId = await gateway.HandleWebhookAsync(
                     payload, ctx.Request.Headers["Stripe-Signature"], ct);
       }
       catch (Exception ex)
       {
              logger.LogWarning(ex, "Webhook Stripe rejeté : signature invalide.");
              return (IResult)Results.BadRequest(new { error = "Signature invalide." });
       }
       if (orderId is null)
              return Results.Ok();   // événement non lié à un paiement : accusé, ignoré

       return await ConfirmPaidAsync(orderId.Value, orders, emails, logger, ct);
})
.WithName("StripeWebhook")
.Produces(StatusCodes.Status200OK)
.ProducesValidationProblem();

// Simulateur de développement : mappé UNIQUEMENT sans clés Stripe (gateway fake).
// Permet de tester toute la boucle commande → paiement → Paid sans compte Stripe.
if (string.IsNullOrEmpty(builder.Configuration["Stripe:SecretKey"]))
{
       api.MapPost("/orders/{id:guid}/payment/fake-confirm", async (Guid id, HttpContext ctx,
              EfOrderService orders, ShopPulse.Application.IOrderEmailSender emails,
              ILogger<Program> logger, CancellationToken ct) =>
       {
              if (await orders.FindByIdAsync(id, ct) is not { } order)
                     return (IResult)Results.NotFound();
              if (order.UserId is not null && order.UserId != ctx.User.FindFirst("sub")?.Value)
                     return (IResult)Results.NotFound();
              return await ConfirmPaidAsync(id, orders, emails, logger, ct);
       })
       .WithName("FakeConfirmPayment")
       .Produces(StatusCodes.Status200OK)
       .ProducesProblem(StatusCodes.Status404NotFound);
}

// ---- Back-office (rôle stock-manager, phase 5) ----
var admin = api.MapGroup("/admin").RequireAuthorization("CanManageStock");

admin.MapGet("/orders", async (string? status, int? page, EfOrderService orders, CancellationToken ct) =>
{
       OrderStatus? filter = null;
       if (!string.IsNullOrWhiteSpace(status))
       {
              if (!Enum.TryParse<OrderStatus>(status, ignoreCase: true, out var parsed))
                     return (IResult)Results.BadRequest(new { error = $"Statut inconnu : « {status} »." });
              filter = parsed;
       }
       var current = Math.Max(1, page ?? 1);
       return Results.Ok(await orders.GetOrdersAsync(filter, (current - 1) * 25, 25, ct));
})
.WithName("AdminGetOrders")
.Produces<ShopPulse.Application.PagedResult<Order>>(StatusCodes.Status200OK);

admin.MapPut("/orders/{id:guid}/status", async (Guid id, SetOrderStatusRequest req,
       EfOrderService orders, ShopPulse.Application.IOrderEmailSender emails,
       ShopPulse.Application.IPaymentGateway gateway,
       IStockPublisher publisher, HybridCache cache,
       ILogger<Program> logger, CancellationToken ct) =>
{
       if (!Enum.TryParse<OrderStatus>(req.Status, ignoreCase: true, out var status))
              return (IResult)Results.BadRequest(new { error = $"Statut inconnu : « {req.Status} »." });

       // Annulation d'une commande PAYÉE : rembourser AVANT de changer le statut.
       // Si le remboursement échoue, on ne touche à rien (409, réessayable) —
       // jamais de commande annulée avec l'argent conservé sans action manuelle.
       if (status == OrderStatus.Cancelled
              && await orders.FindByIdAsync(id, ct) is { Status: OrderStatus.Paid } paid)
       {
              var refund = await gateway.RefundAsync(paid, ct);
              if (refund.Status == ShopPulse.Application.RefundStatus.Failed)
              {
                     logger.LogWarning("Remboursement refusé pour la commande {OrderId} : {Error}",
                            id, refund.Error);
                     return (IResult)Results.Conflict(new { error = $"Remboursement impossible : {refund.Error}" });
              }
              logger.LogInformation("Commande {OrderId} remboursée ({Result}).", id, refund.Status);
       }

       var result = await orders.SetStatusAsync(id, status, ct);
       if (result.Error is not null)
              return (IResult)Results.Conflict(new { error = result.Error });
       if (result.Order is null)
              return (IResult)Results.NotFound();

       // Restock (annulation) : invalider le cache et publier les nouveaux stocks (temps réel).
       if (result.StockUpdates.Count > 0)
       {
              await cache.RemoveByTagAsync("catalog", ct);
              foreach (var (productId, newStock) in result.StockUpdates)
                     await publisher.PublishAsync(productId, newStock);
       }

       // Email de statut : écrit en Outbox par SetStatusAsync, envoyé par le worker.
       return Results.Ok(result.Order);
})
.WithName("AdminSetOrderStatus")
.Produces<Order>(StatusCodes.Status200OK)
.Produces(StatusCodes.Status409Conflict)
.ProducesProblem(StatusCodes.Status404NotFound);

admin.MapPost("/products", async (ShopPulse.Application.ProductUpsert req,
       EfProductService products, HybridCache cache, CancellationToken ct) =>
{
       var result = await products.CreateAsync(req, ct);
       if (result.Product is null)
              return (IResult)Results.BadRequest(new { error = result.Error });
       await cache.RemoveByTagAsync("catalog", ct);
       return Results.Created($"/api/products/{result.Product.Id}", result.Product);
})
.WithName("AdminCreateProduct")
.Produces<Product>(StatusCodes.Status201Created)
.ProducesValidationProblem();

admin.MapPut("/products/{id:int}", async (int id, ShopPulse.Application.ProductUpsert req,
       EfProductService products, HybridCache cache, CancellationToken ct) =>
{
       var result = await products.UpdateAsync(id, req, ct);
       if (result.Product is null)
              return (IResult)Results.BadRequest(new { error = result.Error });
       await cache.RemoveByTagAsync("catalog", ct);
       return Results.Ok(result.Product);
})
.WithName("AdminUpdateProduct")
.Produces<Product>(StatusCodes.Status200OK)
.ProducesValidationProblem();

// Modération des avis (docs/28) : liste récente tous produits + suppression.
admin.MapGet("/reviews", async (EfReviewService reviews, CancellationToken ct) =>
       Results.Ok(await reviews.GetRecentAsync(ct: ct)))
.WithName("AdminGetReviews")
.Produces<IReadOnlyList<ShopPulse.Domain.AdminReview>>(StatusCodes.Status200OK);

admin.MapDelete("/reviews/{id:int}", async (int id, EfReviewService reviews,
       HybridCache cache, CancellationToken ct) =>
{
       if (!await reviews.DeleteAsync(id, ct)) return (IResult)Results.NotFound();
       await cache.RemoveByTagAsync("catalog", ct);   // la moyenne affichée au catalogue change
       return Results.NoContent();
})
.WithName("AdminDeleteReview")
.Produces(StatusCodes.Status204NoContent)
.ProducesProblem(StatusCodes.Status404NotFound);

// Codes promo (docs/29) : liste, création (code normalisé en majuscules), activation.
admin.MapGet("/promo-codes", async (EfPromoService promos, CancellationToken ct) =>
       Results.Ok(await promos.GetAllAsync(ct)))
.WithName("AdminGetPromoCodes")
.Produces<IReadOnlyList<ShopPulse.Domain.PromoCode>>(StatusCodes.Status200OK);

admin.MapPost("/promo-codes", async (CreatePromoCodeRequest req, EfPromoService promos,
       CancellationToken ct) =>
{
       if (!Enum.TryParse<ShopPulse.Domain.PromoKind>(req.Kind, ignoreCase: true, out var kind))
              return (IResult)Results.BadRequest(new { error = $"Type inconnu : « {req.Kind} » (Percent ou Amount)." });
       var (promo, error) = await promos.CreateAsync(req.Code, kind, req.Value, req.ExpiresAt, req.MaxUses,
              req.MinimumSubtotal, ct);
       return promo is null ? Results.BadRequest(new { error }) : Results.Ok(promo);
})
.WithName("AdminCreatePromoCode")
.Produces<ShopPulse.Domain.PromoCode>(StatusCodes.Status200OK)
.Produces(StatusCodes.Status400BadRequest);

admin.MapPut("/promo-codes/{id:int}/active", async (int id, SetPromoActiveRequest req,
       EfPromoService promos, CancellationToken ct) =>
       await promos.SetActiveAsync(id, req.Active, ct)
              ? Results.NoContent()
              : Results.NotFound())
.WithName("AdminSetPromoActive")
.Produces(StatusCodes.Status204NoContent)
.ProducesProblem(StatusCodes.Status404NotFound);

// Gestion des comptes clients (docs/41) : identités Keycloak administrées via le
// service account — la boutique ne persiste aucun compte. Les comptes de service
// sont filtrés côté requête ; un admin ne peut ni se verrouiller lui-même hors
// session courante ni élever un compte au-delà du rôle stock-manager.
admin.MapGet("/users", async (string? search, int? first, int? max,
       KeycloakAdminService users, CancellationToken ct) =>
       Results.Ok(await users.ListUsersAsync(search,
              Math.Max(0, first ?? 0), Math.Clamp(max ?? 50, 1, 100), ct)))
.WithName("AdminListUsers")
.Produces<IReadOnlyList<ShopPulse.Domain.AdminUserAccount>>(StatusCodes.Status200OK);

admin.MapPut("/users/{id}/enabled", async (string id, SetUserEnabledRequest req,
       KeycloakAdminService users, CancellationToken ct) =>
       await users.SetEnabledAsync(id, req.Enabled, ct)
              ? Results.NoContent()
              : Results.NotFound())
.WithName("AdminSetUserEnabled")
.Produces(StatusCodes.Status204NoContent)
.ProducesProblem(StatusCodes.Status404NotFound);

admin.MapPut("/users/{id}/stock-manager", async (string id, SetStockManagerRequest req,
       KeycloakAdminService users, CancellationToken ct) =>
       await users.SetStockManagerAsync(id, req.Granted, ct)
              ? Results.NoContent()
              : Results.NotFound())
.WithName("AdminSetStockManager")
.Produces(StatusCodes.Status204NoContent)
.ProducesProblem(StatusCodes.Status404NotFound);

app.Run();

// Réponse JSON détaillée de /health : statut global + état de chaque dépendance.
static async Task WriteHealthJson(HttpContext context,
       Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport report)
{
       context.Response.ContentType = "application/json; charset=utf-8";
       await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new
       {
              status = report.Status.ToString(),
              totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds),
              checks = report.Entries.Select(e => new
              {
                     name = e.Key,
                     status = e.Value.Status.ToString(),
                     durationMs = Math.Round(e.Value.Duration.TotalMilliseconds),
                     description = e.Value.Description,
              }),
       }));
}

// Confirmation d'un paiement : transition Pending → Paid idempotente + email client.
// Partagée par le webhook Stripe (prod) et le faux endpoint de dev.
static async Task<IResult> ConfirmPaidAsync(Guid orderId, EfOrderService orders,
       ShopPulse.Application.IOrderEmailSender emails,
       Microsoft.Extensions.Logging.ILogger logger, CancellationToken ct)
{
       if (await orders.FindByIdAsync(orderId, ct) is not { } order)
              return Results.NotFound();
       if (order.Status == OrderStatus.Paid)
              return Results.Ok(order);              // rejeu du webhook : rien à refaire

       var result = await orders.SetStatusAsync(orderId, OrderStatus.Paid, ct);
       if (result.Order is null)
              return result.Error is not null
                     ? Results.Conflict(new { error = result.Error })
                     : Results.NotFound();

       // Email de statut : écrit en Outbox par SetStatusAsync, envoyé par le worker.
       return Results.Ok(result.Order);
}

// Rend le Program des top-level statements visible pour WebApplicationFactory (tests d'intégration).
public partial class Program;
