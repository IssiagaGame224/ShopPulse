# 38 — Sauvegarde externalisée : la règle 3-2-1

> **Contexte.** La sauvegarde (docs/23) tenait une seule copie, sur un seul
> support, sur un seul site — le volume `pgbackups` du conteneur. La règle
> 3-2-1 exige : **3** copies, **2** supports différents, **1** hors site.
> Cette évolution pousse chaque archive vérifiée vers un stockage objet
> S3-compatible et alerte si la copie externe n'aboutit plus.

## Pourquoi SeaweedFS (et pas MinIO)

Premier choix naturel : MinIO. **Impossible en novembre 2025** : les images
`minio/minio` et `minio/mc` sur Docker Hub sont devenues privées (abonnement
requis — « pull access denied »), et quay.io renvoie 401 pour les anonymes sur
`quay.io/minio/*`. Retenir **SeaweedFS** (`chrislusf/seaweedfs`, image publique) :
serveur S3-compatible complet en un seul conteneur (`server -dir=/data -s3 -s3.port=9000`).

> **Piège** : sans `-s3.port`, SeaweedFS écoute le S3 sur **8333**, pas 9000 —
> le client mc obtient « connection refused » malgré un service sain.
> Autre piège en chaîne : le paquet Alpine `minio-client` installe le binaire
> **`mcli`**, ni `mc` ni `minio-client` — `backup.sh` crée un lien symbolique.

## Le flux complet

```
db ──pg_dump──▶ archive .tmp ──mv──▶ .dump vérifié (pg_restore --list)
                                        ├─▶ volume local pgbackups (rétention 7)
                                        ├─▶ mc cp ──▶ SeaweedFS bucket (rétention glissante 7 jours)
                                        ├─▶ métrique shoppulse_backup_last_success_epoch_seconds
                                        └─▶ métrique shoppulse_backup_last_upload_epoch_seconds (upload UNIQUEMENT)
```

- Le **bucket est créé par le backup lui-même** (`mc mb --ignore-existing` au
  démarrage) : pas de conteneur d'initialisation, pas d'ordre de démarrage.
- L'**échec d'upload est non fatal** : la copie locale vérifiée reste le filet
  de base ; la métrique d'upload n'étant pas rafraîchie, l'alerte sonnera.
- **Fichier de métrique séparé** (`shoppulse_upload.prom`) : un échec d'upload
  ne doit pas effacer l'ancienne valeur — c'est sa **vieillesse** qui signale
  la panne (pattern *textfile* de docs/34).
- Identifiants : SeaweedFS en dev accepte l'**anonyme** (`MC_HOST_backup=
  http://:@s3:9000` — userinfo vide). En production : un vrai compte, un vrai
  endpoint distant, un magasin de secrets.

## Alerte dédiée

`BackupUploadTooOld` (`absent(…) or time() - … > 26 h`, *warning*) : la copie
externe est absente ou vieille. Complémentaire de `BackupTooOld` (dump local)
et `BackupNeverSucceeded` : le dump local peut être sain pendant que la copie
externe est cassée — les deux sont surveillées indépendamment.

## Vérification : tout est prouvé, dont la restauration depuis la copie externe

1. `docker compose up -d` : SeaweedFS démarre, le backup installe `mc`,
   crée le bucket, dump + vérifie + pousse : `copie externe : backup/
   shoppulse-backups/shoppulse-… .dump`.
2. `mc ls backup/shoppulse-backups/` confirme l'objet ; la métrique d'upload
   apparaît sur node-exporter.
3. **Restauration depuis la copie externe** (le vrai test 3-2-1) :
   `mc cp` l'objet vers /tmp du conteneur backup → base scratch `restorecheck`
   → `pg_restore` → comptages : **203 produits, 3 catégories, 4 promos,
   274 commandes** restaurées → base scratch supprimée.
4. **Alerte prouvée** comme en docs/26 et docs/34 : `for:` raccourci à 30 s le
   temps de la preuve (fichier restauré ensuite), horodatage d'upload falsifié
   à 2001 → `BackupUploadTooOld` **firing** et email `[FIRING]` reçu dans
   Mailpit ; un `--once` ultérieur rafraîchit la métrique.

## Bilan

- la règle 3-2-1 tient désormais : dump local + copie objet sur un second
  support ; le « hors site » est démontré par la chaîne technique (endpoint
  S3 distinct) même si le conteneur vit sur le même hôte en dev ;
- chaque étape publie sa propre métrique et sa propre alerte — on sait
  toujours *laquelle* des deux copies est en panne.

**Limites** (volontaires) : la copie externe reste sur le même hôte physique
en dev (un vrai hors-site = changer `MC_HOST_backup` vers un endpoint distant,
rien d'autre) ; identifiants anonymes (dev uniquement) ; l'échec d'upload n'est
pas ré-essayé immédiatement (prochaine itération, 24 h, ou `--once` manuel) ;
le scan Trivy des images (docs/35) s'appliquerait à SeaweedFS si la CI
construisait cette image — elle est tirée telle quelle.
