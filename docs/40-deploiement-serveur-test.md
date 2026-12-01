# 40 — Déploiement automatique vers un serveur de test

> **Contexte.** La CD publie des images GHCR (docs/30) mais personne ne les
> déploie : « publier sans déployer » laisse la dernière main au copier-coller
> SSH. Cette évolution ferme la boucle sur un **serveur de test** : un conteneur
> SSH simulé cible un déploiement réel (`git archive` → `compose pull` →
> `up -d` → sonde de fumée), rejoué à l'identique par un workflow manuel.

## Le serveur de test : une cible SSH « distante » sans nuage

`docker/testserver/Dockerfile` construit la cible : sshd (clé publique
uniquement, utilisateur `deploy`) + client Docker + plugin Compose, basé sur
l'image `postgres:17-alpine` (déjà en cache partout dans le projet) — les
clients viennent des **dépôts Alpine** (`docker-cli`, `docker-cli-compose`),
sans téléchargement direct : le plugin Compose récupéré depuis GitHub Releases
a bloqué deux builds complets sur le réseau de la machine de dev (**piège de
fiabilité** consigné ici). Le conteneur pilote le **Docker de l'hôte** via son
socket monté — c'est ce qui le fait tenir lieu de serveur distant tout en
restant 100 % local et gratuit.

- `docker-compose.testserver.yml` — le démarre (port 2222, clé publique
  montée en lecture seule depuis `docker/testserver/authorized_keys`).
- La paire de clés est **jetable et gitignored** : la privée reste chez le
  déployeur, la publique est la seule chose que connaît le serveur.

> **Piège** : un serveur SSH sans clé publique montée **refuse de démarrer**
> (l'entrypoint vérifie et sort en erreur explicite) — mieux vaut un échec
> franc qu'un sshd ouvert au monde.

Quatre autres pièges, appris en branchant la cible pour de vrai :

1. **Compte verrouillé par Alpine** : `adduser -D` écrit `!` dans shadow, et
   sshd refuse la clé publique d'un compte verrouillé (« invalid user »).
   `sed 's/^deploy:!:/deploy:*:/' /etc/shadow` — `*` = aucun mot de passe
   valide, **non** verrouillé.
2. **Bind mount Windows en 0777** : sshd (StrictModes) rejette un
   authorized_keys mondiablement inscriptible. Le montage se fait hors de
   `~/.ssh` (`/keys`) et l'**entrypoint le copie** avec `chmod 400` au démarrage.
3. **Socket Docker `root:root 0660`** : l'utilisateur SSH ne peut pas l'utiliser.
   `adduser deploy root` (groupe de l'image) — sans toucher aux permissions
   de l'hôte. (Dev uniquement ; une vraie cible donne son socket à un groupe
   docker dédié.)
4. **Buildkit qui interroge Docker Hub** (HEAD de métadonnées, même image
   locale présente) a gelé les builds pendant que le réseau y était mauvais :
   `DOCKER_BUILDKIT=0 docker build …` quand la registry tergiverse.
5. **`compose pull` sans filet** : une registry en peine (quay.io en a fait
   les frais — timeouts TLS sur les couches Keycloak) bloquait tout le
   déploiement alors que l'image locale était valide. `--ignore-pull-failures`
   : le redeploy ne dépend plus d'une registry tierce saine pour les images
   déjà présentes.

## La pile de test à côté de la pile de dev

`docker/compose.test-deploy.yml` remappe les ports publiés (15xxx) : 5026 (dev)
vs 15026 (test), 5299 vs 15299, Keycloak 8080 vs 18080. Le projet compose
`shoppulse-test` isole en plus les volumes.

> **Piège central du serveur simulé** : avec un socket monté, le conteneur
> SSH pilote le démon de l'hôte — mais les **bind mounts se résolvent côté
> démon**, jamais dans le conteneur. Les services à montages fichiers
> (keycloak realm, prometheus/alertmanager, backup.sh) ne peuvent donc pas
> démarrer tels quels sur la cible simulée. Le déploiement de test se limite
> aux services **sans bind mount** (`db api web mailpit`) : le mécanisme
> complet est prouvé, et une VRAIE cible — qui possède son propre système de
> fichiers — déploie la pile entière avec les mêmes commandes, sans liste de
> services.

## La procédure de déploiement (workflow `deploy-test.yml`, manuel)

1. **Envoi de la révision** : `git archive HEAD docker-compose.yml docker/`
   envoyée en pipe SSH et extraite dans `/srv/shoppulse` — le serveur reçoit
   les configs **telles quelles du commit déployé**, pas une copie locale.
   Sur la cible simulée, `/srv/shoppulse` est un montage du dossier hôte
   `deploy-test-server/` (gitignored) : c'est ce qui rend l'extraction
   visible côté démon pour les chemins relatifs.
2. **Pull GHCR + redémarrage** : les images publiées par la CD (docs/30),
   projet `shoppulse-test`, surcharges images + ports. `--ignore-pull-failures`
   : une registry tierce en peine ne bloque pas le redeploy quand l'image
   locale est valide.
3. **Sonde de fumée** : la boutique doit répondre en 200 sur le port de test.

Déclenchement **manuel** (`workflow_dispatch`) : la cible de test est un
conteneur local, inaccessible aux runners GitHub. Pour un vrai serveur : même
workflow, mêmes étapes — seuls `host`/`port`/`user` (entrées) et la clé SSH
(secret) changent.

## Vérification : déploiement réel de bout en bout

Sur la machine de dev (chaque étape rejoue exactement le workflow) :

```
ssh-keygen -t ed25519 -f docker/testserver/id_deploytest -N "" -C deploytest
cp docker/testserver/id_deploytest.pub docker/testserver/authorized_keys
docker compose -f docker-compose.testserver.yml up -d --build
ssh -i docker/testserver/id_deploytest -p 2222 deploy@localhost "docker version"   # canal SSH OK
git archive HEAD docker-compose.yml docker/ | ssh -i … -p 2222 deploy@localhost \
  'tar -x -C /srv/shoppulse'
ssh -i … -p 2222 deploy@localhost 'cd /srv/shoppulse && docker compose -p shoppulse-test \
  -f docker-compose.yml -f docker/compose.images-override.yml \
  -f docker/compose.test-deploy.yml pull --ignore-pull-failures db api web mailpit && … up -d … db api web mailpit'
curl -s -o /dev/null -w '%{http_code}' http://localhost:15026/fr     # 200
```

Preuves obtenues : canal SSH par clé (docker version servi à travers le
socket monté), révision extraite sur la cible, images tirées de GHCR
(`ghcr.io/issiagagame224/shoppulse-web:latest` effectivement en cours sur
`shoppulse-test-web-1`), boutique de test servie en français sur :15026 —
**pendant que la pile de dev continue de répondre sur :5026**. Nettoyage :
`docker compose -p shoppulse-test -f … down` (ajouter `-v` pour les volumes).

## Bilan

- la chaîne « commit → image GHCR → serveur → boutique en ligne » est bouclée
  et **rejouable en une commande** ;
- `git archive` garantit que ce qui est déployé est exactement le commit
  demandé — pas l'état sale d'un poste de travail ;
- le serveur de test est un équipement pédagogique complet : remplacer la
  cible par un vrai hôte ne change que trois entrées et un secret.

**Limites** (volontaires) : déclenchement manuel (un déploiement par push sur
`main` viendrait après un premier run réussi sur la cible réelle) ; le
workflow n'est pas joué par la CI (cible locale) — ses étapes sont identiques
à la procédure locale vérifiée ; la pile déployée sur la cible simulée se
limite aux services sans bind mount (piège du socket partagé, ci-dessus) —
une cible réelle déploie tout ; la sonde ne vérifie que la page d'accueil
(français), pas un parcours d'achat complet ; le login Keycloak sur le port
remappé (18080) exigerait une configuration d'émetteur dédiée — hors scope
du test de déploiement.
