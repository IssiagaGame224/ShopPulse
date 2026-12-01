# Serveur de TEST pour la CD de déploiement (chapitre docs/40) — jamais en production.
# Simule une cible SSH « distante » : sshd + client Docker + plugin Compose,
# le tout pilotant le Docker de l'HÔTE via son socket monté. Base postgres:17-alpine
# (déjà en cache sur les postes du projet) — les clients Docker viennent des dépôts
# Alpine, sans téléchargement GitHub (piège de fiabilité consigné dans docs/40).
FROM postgres:17-alpine

RUN apk add --no-cache openssh-server openssh-keygen docker-cli docker-cli-compose rsync \
 && ssh-keygen -A \
 && adduser -D deploy \
 # Alpine verrouille le compte (« ! » dans shadow) : sshd refuse même la clé
 # publique (« invalid user ») — « * » = aucun mot de passe valide, NON verrouillé.
 && sed -i 's/^deploy:!:/deploy:*:/' /etc/shadow \
 # Socket Docker monté root:root 0660 : le groupe root de l'image le rend
 # utilisable par deploy SANS toucher aux permissions de l'hôte (dev uniquement).
 && adduser deploy root \
 && mkdir -p /home/deploy/.ssh /srv/shoppulse /run/sshd \
 && chown -R deploy:deploy /home/deploy /srv/shoppulse

COPY sshd_config /etc/ssh/sshd_config
COPY entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh

EXPOSE 22
ENTRYPOINT ["/entrypoint.sh"]
