#!/bin/sh
# Entrée du serveur de TEST (docs/40) : vérifie la clé montée puis sshd au premier plan.
set -e

if [ ! -s /home/deploy/.ssh/authorized_keys ]; then
    echo "[testserver] authorized_keys manquant ou vide : générer une paire jetable (voir docs/40)."
    exit 1
fi

exec /usr/sbin/sshd -D -e
