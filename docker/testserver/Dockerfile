# Serveur de TEST pour la CD de déploiement (chapitre docs/40) — jamais en production.
# Simule une cible SSH « distante » : sshd + client Docker + plugin Compose,
# le tout pilotant le Docker de l'HÔTE via son socket monté (d'où le build sur
# l'image docker-cli officielle). La clé publique du déployeur est montée en
# lecture seule (docker/testserver/authorized_keys, gitignored).
FROM docker:27-cli

RUN apk add --no-cache openssh-server rsync \
 && ssh-keygen -A \
 && adduser -D deploy \
 && mkdir -p /home/deploy/.ssh /srv/shoppulse /run/sshd \
 && chown -R deploy:deploy /home/deploy /srv/shoppulse

# Plugin Compose (version épinglée — pas de latest sur un chemin de déploiement).
ARG COMPOSE_VERSION=2.32.4
RUN mkdir -p /usr/local/lib/docker/cli-plugins \
 && wget -q -O /usr/local/lib/docker/cli-plugins/docker-compose \
      "https://github.com/docker/compose/releases/download/v${COMPOSE_VERSION}/docker-compose-linux-x86_64" \
 && chmod +x /usr/local/lib/docker/cli-plugins/docker-compose

COPY sshd_config /etc/ssh/sshd_config
COPY entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh

EXPOSE 22
ENTRYPOINT ["/entrypoint.sh"]
