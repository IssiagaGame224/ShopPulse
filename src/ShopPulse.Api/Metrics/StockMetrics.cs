using System.Diagnostics.Metrics;
using ShopPulse.Infrastructure.Persistence;

namespace ShopPulse.Api.Metrics;

/// <summary>Jauge métier « stock bas » exposée sur /metrics (alerting métier, docs/34).
/// Stock bas = stock supérieur à zéro mais sous le seuil configurable
/// (Store:LowStockThreshold, défaut 10) : la réapprovisionnement est à planifier
/// avant la rupture. Le stock à zéro n'est PAS compté : c'est un état catalogue
/// volontaire du seed (~1 produit sur 7), pas un signal de réapprovisionnement.</summary>
public sealed class StockMetrics
{
       private static readonly Meter _meter = new("ShopPulse.Api.Metrics");

       // Piège : le Meter est static donc partagé entre tous les hôtes —
       // chaque WebApplicationFactory (tests d'intégration) créerait sinon un
       // callback de plus et la jauge renverrait N fois la valeur réelle sur /metrics.
       private static int _enregistré;

       private readonly IServiceScopeFactory _scopes;
       private readonly int _seuil;

       public StockMetrics(IServiceScopeFactory scopes, IConfiguration config)
       {
              _scopes = scopes;
              _seuil = config.GetValue("Store:LowStockThreshold", 10);
              if (Interlocked.Exchange(ref _enregistré, 1) == 0)
                     _meter.CreateObservableGauge(
                            "shoppulse_low_stock_products",
                            ObserverStockBas,
                            description: "Produits au-dessus de zéro mais sous le seuil de réapprovisionnement.");
       }

       // Collecté à chaque scrape Prometheus : la valeur reflète toujours la base.
       // Une portée de services dédiée car le callback n'a pas de HttpContext.
       private Measurement<int> ObserverStockBas()
       {
              using var scope = _scopes.CreateScope();
              var db = scope.ServiceProvider.GetRequiredService<ShopPulseDbContext>();
              return new Measurement<int>(db.Products.Count(p => p.Stock > 0 && p.Stock < _seuil));
       }
}
