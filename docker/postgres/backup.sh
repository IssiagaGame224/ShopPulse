#!/bin/sh
# ShopPulse — sauvegarde périodique de la base PostgreSQL.
#
# Deux modes :
#   sp-backup.sh          boucle infinie : une sauvegarde, puis une toutes les
#                         BACKUP_INTERVAL secondes (mode du service compose « backup »)
#   sp-backup.sh --once   une seule sauvegarde puis sortie (déclenchement manuel :
#                         docker compose exec backup sh /usr/local/bin/sp-backup.sh --once)
#
# Configuration par variables d'environnement :
#   PGHOST / PGPORT / PGUSER / PGPASSWORD / PGDATABASE  (standard libpq)
#   BACKUP_DIR        répertoire de sortie            (défaut : /backups)
#   BACKUP_RETENTION  nombre de sauvegardes conservées (défaut : 7)
#   BACKUP_INTERVAL   secondes entre deux sauvegardes  (défaut : 86400 = 24 h)
#   BACKUP_TEXTFILE_DIR  répertoire « textfile » d'un node-exporter (docs/34) :
#                        y est écrite la métrique shoppulse_backup_last_success_epoch_seconds
#                        après chaque sauvegarde vérifiée ; Prometheus alerte
#                        (BackupTooOld) si elle n'est pas rafraîchie. Vide = désactivé.
#   BACKUP_S3_BUCKET    bucket S3 cible de la copie externe (docs/38, règle
#                       3-2-1). Vide = pas d'externalisation (comportement docs/23).
#                       Le client mc lit l'alias « backup » dans la variable
#                       MC_HOST_backup (http://user:motdepasse@hote:port —
#                       userinfo vide = accès anonyme, accepté par SeaweedFS en dev).
#                       Le bucket est créé ici (idempotent) au démarrage.
#   BACKUP_S3_RETENTION fenêtre de rétention côté objet (défaut : 7d, syntaxe mc).
set -eu

BACKUP_DIR="${BACKUP_DIR:-/backups}"
BACKUP_RETENTION="${BACKUP_RETENTION:-7}"
BACKUP_INTERVAL="${BACKUP_INTERVAL:-86400}"
BACKUP_TEXTFILE_DIR="${BACKUP_TEXTFILE_DIR:-}"
BACKUP_S3_BUCKET="${BACKUP_S3_BUCKET:-}"

# Client MinIO requis uniquement si une copie externe est configurée.
if [ -n "$BACKUP_S3_BUCKET" ] && ! command -v mc >/dev/null 2>&1; then
    echo "[backup] installation du client MinIO (apk add minio-client)…"
    apk add --no-cache minio-client
    # Alpine nomme le binaire « mcli », ni « mc » ni « minio-client » : lien pour
    # unifier (piège consigné dans docs/38).
    ln -sf "$(command -v mcli)" /usr/local/bin/mc
    # Bucket idempotent : l'échec n'est pas fatal ici (le service s3 peut démarrer
    # après) — l'upload échouera alors, et BackupUploadTooOld le signalera.
    mc mb --ignore-existing "backup/$BACKUP_S3_BUCKET" || true
fi

dump_once() {
    ts="$(date +%Y%m%d-%H%M%S)"
    final="$BACKUP_DIR/shoppulse-$ts.dump"
    tmp="$final.tmp"

    # Écriture dans un fichier temporaire puis renommage atomique : une
    # sauvegarde interrompue (kill, panne) ne laisse jamais un .dump tronqué
    # qu'une restauration confondrait avec une archive valide.
    pg_dump --format=custom --file="$tmp"
    mv "$tmp" "$final"

    # Vérification d'intégrité immédiate : une archive illisible est détectée
    # maintenant, pas le jour de la restauration.
    pg_restore --list "$final" > /dev/null

    publie_textfile_metric
    pousse_vers_s3
    echo "[backup] $(date '+%Y-%m-%d %H:%M:%S') $final ($(du -h "$final" | cut -f1))"
    apply_retention
}

# Copie externe de l'archive VÉRIFIÉE vers le bucket MinIO/S3 configuré (docs/38).
# Échec NON fatal : la copie locale reste le filet de base ; la métrique d'upload
# n'étant pas rafraîchie, l'alerte BackupUploadTooOld le signalera. La rétention
# côté objet miroite la rétention locale (fenêtre glissante).
pousse_vers_s3() {
    [ -n "$BACKUP_S3_BUCKET" ] || return 0
    cible="backup/$BACKUP_S3_BUCKET/$(basename "$final")"
    if mc cp "$final" "$cible"; then
        publie_metric_upload
        mc rm --recursive --force --older-than "${BACKUP_S3_RETENTION:-7d}" "backup/$BACKUP_S3_BUCKET/" > /dev/null 2>&1 || true
        echo "[backup] copie externe : $cible"
    else
        echo "[backup] AVERTISSEMENT : échec de la copie externe vers $BACKUP_S3_BUCKET" >&2
    fi
}

# Horodatage de la dernière sauvegarde RÉUSSIE (dump + vérification pg_restore),
# relu par node-exporter et scrapé par Prometheus (règle BackupTooOld, docs/34).
# Écriture atomique tmp+mv : node-exporter ignore un fichier en cours d'écriture.
publie_textfile_metric() {
    [ -n "$BACKUP_TEXTFILE_DIR" ] || return 0
    mkdir -p "$BACKUP_TEXTFILE_DIR"
    prom="$BACKUP_TEXTFILE_DIR/shoppulse_backup.prom"
    tmp="$prom.tmp"
    {
        echo "# HELP shoppulse_backup_last_success_epoch_seconds Horodatage epoch de la dernière sauvegarde PostgreSQL vérifiée."
        echo "# TYPE shoppulse_backup_last_success_epoch_seconds gauge"
        echo "shoppulse_backup_last_success_epoch_seconds $(date +%s)"
    } > "$tmp"
    mv "$tmp" "$prom"
}

# Horodatage de la dernière copie externe RÉUSSIE — n'est écrit QUE par un upload
# abouti : son absence ou son âge = règle 3-2-1 rompue (règle BackupUploadTooOld,
# docs/38). Fichier séparé : un échec d'upload ne doit pas effacer l'ancienne
# valeur (la métrique DOIT vieillir pour que l'alerte sonne).
publie_metric_upload() {
    [ -n "$BACKUP_TEXTFILE_DIR" ] || return 0
    prom="$BACKUP_TEXTFILE_DIR/shoppulse_upload.prom"
    tmp="$prom.tmp"
    {
        echo "# HELP shoppulse_backup_last_upload_epoch_seconds Horodatage epoch de la dernière copie externe réussie."
        echo "# TYPE shoppulse_backup_last_upload_epoch_seconds gauge"
        echo "shoppulse_backup_last_upload_epoch_seconds $(date +%s)"
    } > "$tmp"
    mv "$tmp" "$prom"
}

apply_retention() {
    # Conserve les BACKUP_RETENTION archives les plus récentes, supprime le reste.
    count=0
    for f in $(ls -1t "$BACKUP_DIR"/shoppulse-*.dump 2>/dev/null); do
        count=$((count + 1))
        if [ "$count" -gt "$BACKUP_RETENTION" ]; then
            echo "[backup] rétention : suppression de $f"
            rm -f "$f"
        fi
    done
}

mkdir -p "$BACKUP_DIR"

if [ "${1:-}" = "--once" ]; then
    dump_once
    exit 0
fi

echo "[backup] démarrage : base $PGDATABASE sur $PGHOST, intervalle ${BACKUP_INTERVAL}s, rétention $BACKUP_RETENTION"
while true; do
    dump_once
    sleep "$BACKUP_INTERVAL"
done
