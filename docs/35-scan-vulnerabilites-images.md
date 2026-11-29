# 35 — Scan de vulnérabilités des images Docker en CI

> **Contexte.** L'audit NuGet (bloquant à la build, `Directory.Build.props`)
> couvre les dépendances .NET — pas le système d'exploitation, les bibliothèques
> native et les outils installés dans les images Docker. Une image construite
> sur une base obsolète passe la build en vert tout en embarquant des CVE
> connues. Cette évolution ferme ce trou : chaque PR est scannée **avant** merge.

## Le job `scan` de la CI

Troisième job de `.github/workflows/ci.yml` (après build + tests rapides et
E2E + A11y), en matrice sur les deux images :

1. **Build de l'image sans push** (`docker/build-push-action`, `load: true`,
   bénéficie du cache BuildKit GHA déjà utilisé par la CD, docs/30) ;
2. **Trivy en direct via son image Docker épinglée** (`aquasec/trivy:0.76.2`,
   socket du démon monté) : `--severity HIGH,CRITICAL --exit-code 1` — une CVE
   high ou critical **casse le job**, le tableau complet reste dans les journaux.

Deux décisions documentées :

- **HIGH/CRITICAL, pas MEDIUM** : NuGetAudit échoue dès *moderate* car les
  dépendances .NET sont directement remplaçables (`dotnet add package`).
  Les CVE d'images touchent surtout des paquets du système dont la correction
  dépend de la publication d'une base plus récente — seuiller plus bas créerait
  du bruit sans levier immédiat. À resserrer si l'expérience le justifie.
- **Pas de SARIF** vers l'onglet *Code scanning* : ça exige GitHub Advanced
  Security (payant sur dépôt privé). Le tableau journal reste la sortie.

> **Piège** : ne pas passer par `aquasecurity/trivy-action` — la v0.30.0
> référence en interne `aquasecurity/setup-trivy@v0.2.2`, dont le tag n'existe
> plus (« unable to resolve action » au *Set up job*). L'image Docker épinglée
> supprime cette dépendance cachée ; scanner l'image soi-même = commande
> identique à celle vérifiée localement.

## Vérification

- Scan local des deux images de la pile (même commande que la CI) :
  `docker run --rm -v /var/run/docker.sock:/var/run/docker.sock aquasec/trivy:latest image --severity HIGH,CRITICAL <image>` —
  aucune CVE high/critical sur `shoppulse-api` ni `shoppulse-web` au jour du
  chapitre (rapports ci-dessous).
- Le job s'intègre à la CI existante : il s'exécute sur chaque PR et chaque
  push sur `main`, en parallèle des deux jobs requis (aucune sérialisation
  ajoutée).

## Bilan

- la pyramide de sécurité est complète : **code** (analyseurs +
  TreatWarningsAsErrors), **dépendances .NET** (NuGetAudit bloquant),
  **images** (Trivy en CI) ;
- le scan se fait sur l'image **construite par la PR elle-même**, pas sur
  `latest` — la traçabilité commit → image → rapport est exacte.

**Limites** (volontaires) : pas d'analyse des dépendances de l'image
(`--scanners vuln` par défaut ; les secrets et les mauvaises configurations ne
sont pas scannés) ; la base Trivy est téléchargée à chaque run (~1 min) — un
cache runner ou un miroir la rendrait plus rapide ; la CD (docs/30) ne rescanne
pas l'image publiée : c'est le même commit que la CI vient de valider, un
rescan ne découvrirait rien de nouveau.
