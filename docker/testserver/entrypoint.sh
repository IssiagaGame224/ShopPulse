#!/bin/sh
# Entrée du serveur de TEST (docs/40) : prépare la clé (le montage Windows est
# 0777 — sshd l'exigerait sinon en StrictModes), vérifie-la puis sshd au premier plan.
set -e

src=/keys/authorized_keys
if [ ! -s "$src" ]; then
    echo "[testserver] authorized_keys manquant ou vide : générer une paire jetable (voir docs/40)."
    exit 1
fi

cp "$src" /home/deploy/.ssh/authorized_keys
chown deploy:deploy /home/deploy/.ssh/authorized_keys
chmod 400 /home/deploy/.ssh/authorized_keys

exec /usr/sbin/sshd -D -e
