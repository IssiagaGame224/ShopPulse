# 40 — Déploiement automatique vers un serveur de test

> **Contexte.** La CD publie des images GHCR (docs/30) mais personne ne les
> déploie : « publier sans déployer » laisse la dernière main au copier-coller
> SSH. Cette évolution ferme la boucle sur un **serveur de test** : un conteneur
> SSH simulé cible un déploiement réel (`git archive` → `compose pull` →
> `up -d` → sonde de fumée), rejoué à l'identique par un workflow manuel.

## Le serveur de test : une cible SSH « distante » sans nuage

`docker/testserver/Dockerfile` construit la cible : sshd (clé publique
uniquement, utilisateur `deploy`) + client Docker + plugin Compose, basé sur
l'image `docker-cli` officielle. Le conteneur pilote le **Docker de l'hôte**
via son socket monté — c'est ce qui le fait tenir lieu de serveur distant tout
en restant 100 % local et gratuit.

- `docker-compose.testserver.yml` — le démarre (port 2222, clé publique
  montée en lecture seule depuis `docker/testserver/authorized_keys`).
- La paire de clés est **jetable et gitignored** : la privée reste chez le
  déployeur, la publique est la seule chose que connaît le serveur.

> **Piège** : un serveur SSH sans clé publique montée **refuse de démarrer**
> (l'entrypoint vérifie et sort en erreur explicite) — mieux vaut un échec
> franc qu'un sshd ouvert au monde.

## La pile de test à côté de la pile de dev

`docker/compose.test-deploy.yml` remappe **chaque port publié** (15xxx-19xxx) :
5026 (dev) vs 15026 (test), 5299 vs 15299, Keycloak 8080 vs 18080… Le projet
compose `shoppulse-test` isole en plus les volumes. Les flux internes
(web → api → db, backup → s3) restent sur le réseau compose, inchangés.

## La procédure de déploiement (workflow `deploy-test.yml`, manuel)

1. **Envoi de la révision** : `git archive HEAD docker-compose.yml docker/`
   envoyée en pipe SSH et extraite dans `/srv/shoppulse` — le serveur reçoit
   les configs **telles quelles du commit déployé**, pas une copie locale.
2. **Pull GHCR + redémarrage** : les images publiées par la CD (docs/30),
   projet `shoppulse-test`, surcharges images + ports.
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
  'mkdir -p /srv/shoppulse && tar -x -C /srv/shoppulse'
ssh -i … -p 2222 deploy@localhost 'cd /srv/shoppulse && docker compose -p shoppulse-test \
  -f docker-compose.yml -f docker/compose.images-override.yml \
  -f docker/compose.test-deploy.yml pull && … up -d --remove-orphans'
curl -s -o /dev/null -w '%{http_code}' http://localhost:15026/fr     # 200
```

Preuves obtenues : canal SSH par clé (socket Docker piloté à travers),
images tirées **anonymement de GHCR** (dépôt public), pile de test complète
(11 services) active sous le projet `shoppulse-test`, boutique servie en
français sur :15026 pendant que la pile de dev continue sur :5026 — les deux
coexistent. Nettoyage : `docker compose -p shoppulse-test -f … down -v`.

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
à la procédure locale vérifiée ; la sonde ne vérifie que la page d'accueil
(français), pas un parcours d'achat complet ; le login Keycloak sur le port
remappé (18080) exigerait une configuration d'émetteur dédiée — hors scope
du test de déploiement.
