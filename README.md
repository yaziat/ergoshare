# ErgoShare Secure

**Répartition homme / cobot guidée par l'ergonomie, sur un réseau industriel sécurisé.**

Une caméra mesure la posture de l'opérateur (MediaPipe) et calcule un score de pénibilité **RULA** par tâche.
Un optimiseur (PuLP) donne au **cobot** les tâches les plus pénibles, en gardant homme et cobot sous le **takt de 60 s**.
Le cobot (un UR5e simulé dans **Unity**) exécute le plan. Tous les échanges passent par un broker **MQTT chiffré (TLS)**,
et chaque ordre du cobot est **signé (HMAC-SHA256)**, protégé contre le **rejeu** et vérifié contre des **limites de sûreté**.

Auteur : ATTARCA Mohamed Elyazid — ENSA Béni Mellal (TDI). Conception : `docs/ErgoShare_Secure_Conception.pdf`.

## Résultats (tests de validation, `docs/indicateurs.md`)

| Indicateur | Objectif | Mesure |
|---|---|---|
| Latence image → RULA | < 0,5 s | 48 ms |
| Images par seconde | ≥ 15 | 15 |
| RULA moyen de l'homme | −1 point | 4,60 → 3,07 (−1,53) ; charge −76 % |
| Cadence homme / cobot | ≤ 60 s | 32 s / 48 s (cycle réel du cobot : 52 s) |
| Ordres légitimes refusés | 0 / 50 | 0 / 50 |
| Attaques bloquées | 100 % | 16 / 16 essais |
| Vie privée | aucune image | aucune image, pseudonymes, purge à 30 jours |

## Architecture

```mermaid
flowchart LR
    CAM["Caméra<br/>vision/pose_service.py"] -- "ergo/pose, ergo/rula" --> B(("Broker MQTT<br/>TLS 8883 + ACL"))
    B -- "ergo/rula" --> OPT["Optimiseur<br/>optim/service_optim.py"]
    OPT -- "plan/affectation" --> B
    B -- "plan/affectation" --> CTRL["Contrôleur<br/>control/controleur.py"]
    CTRL -- "cobot/cmd (signé HMAC)" --> B
    B -- "cobot/cmd" --> U["Jumeau Unity<br/>OrderVerifier + ZoneSecurite"]
    U -- "cobot/etat, securite/alerte" --> B
    B --> HMI["IHM Streamlit<br/>hmi/app.py"]
    HMI -- "hmi/commande" --> B
    CAM -. "bilans (sans image)" .-> DB[("SQLite<br/>data/ergoshare.db")]
```

| Compte MQTT | Lit | Écrit |
|---|---|---|
| `vision` | `hmi/commande` | `ergo/#` |
| `optim` | `ergo/rula`, `hmi/commande` | `plan/affectation` |
| `controleur` | `plan/#`, `cobot/etat` | `cobot/cmd`, `securite/alerte` |
| `cobot` (Unity) | `cobot/cmd`, `ergo/pose`, `plan/affectation`, `hmi/commande` | `cobot/etat`, `securite/alerte` |
| `hmi` | tout | `hmi/commande` |

## Sécurité : défense en profondeur

| Barrière | Contre | Où |
|---|---|---|
| TLS 1.2 (port 8883, 1883 fermé) | écoute du réseau | `config/mosquitto.conf` |
| Comptes + ACL par topic | faux ordres depuis un autre service | `config/acl` |
| Signature HMAC-SHA256 | faux ordre, ordre modifié (même avec un mot de passe volé) | `control/signer.py`, `OrderVerifier.cs` |
| Anti-rejeu (`seq` croissant, âge ≤ 2 s) | renvoi d'un vrai ordre capturé | `OrderVerifier.cs` |
| Limites (vitesse, angles, espace de travail) | ordre signé mais dangereux | `OrderVerifier.cs` |
| Zone de sécurité (vitesse et distance) | bras trop près de l'ouvrier | `ZoneSecurite.cs` |
| Mode sûr + réarmement humain | attaque répétée (3 refus en 30 s) | `OrderVerifier.cs`, `hmi/interrupteur.py` |
| Journal des alertes | analyse après incident | `hmi/journal.py` |
| Vie privée : aucune image, pseudonymes `OP-XXXX`, purge 30 j | copie de la base | `db/store.py` |

Les secrets ne sont **jamais** dans Git : `config/certs/*`, `config/passwd`, `config/hmac.key` (voir `.gitignore`).
Les mots de passe MQTT passent par des variables d'environnement `ERGO_<COMPTE>_PASS`.

## Installation (Windows)

1. Python 3.12+, Mosquitto, Unity 6 (6000.6), une webcam.
2. Dépendances :
   ```powershell
   python -m venv .venv
   .\.venv\Scripts\pip install -r requirements.txt
   ```
3. Modèle MediaPipe : `vision/models/pose_landmarker_*.task` (non versionné).
4. Secrets (à créer une fois, jamais sur Git) :
   - certificats TLS dans `config/certs/` (CA + `server.crt` / `server.key`, OpenSSL) ;
   - comptes : `mosquitto_passwd -c config/passwd vision` puis `optim`, `controleur`, `cobot`, `hmi` ;
   - clé HMAC (32 octets au hasard, partagée contrôleur / Unity) :
     ```powershell
     .\.venv\Scripts\python -c "import secrets; open('config/hmac.key','w').write(secrets.token_hex(32))"
     ```

## Lancer la démo (depuis la racine `ergoshare`, un terminal par ligne)

Chaque service demande son mot de passe : `$env:ERGO_<COMPTE>_PASS = Read-Host "mdp <compte>"`.

| # | Service | Commande |
|---|---|---|
| 1 | Broker | `& "C:\Program Files\mosquitto\mosquitto.exe" -c config\mosquitto.conf -v` |
| 2 | Vision (`vision`) | `.\.venv\Scripts\python vision\pose_service.py` |
| 3 | Optimiseur (`optim`) | `.\.venv\Scripts\python -m optim.service_optim` |
| 4 | Contrôleur (`controleur`) | `python -m control.controleur` |
| 5 | Jumeau | Unity → scène `Usine` → **Play** |
| 6 | IHM (`hmi`) | `.\.venv\Scripts\streamlit run hmi/app.py` |
| 7 | Journal (`hmi`) | `.\.venv\Scripts\python -m hmi.journal` |

`vision/pose_service.py` se lance avec le **chemin du fichier** (il importe ses voisins du dossier `vision/`) ;
tous les autres avec `python -m dossier.module` (ils importent depuis d'autres dossiers).

Dans la fenêtre vision : `1`…`5` = mesurer la tâche T1…T5, `s` = arrêter et enregistrer, `c` = calibrer, `q` = quitter.

## Commandes utiles

| Commande | Effet |
|---|---|
| `python -m hmi.interrupteur on` / `off` | protection ON / OFF (démo : les attaques passent) |
| `python -m hmi.interrupteur rearmer` | sortir le cobot du mode sûr |
| `python -m hmi.journal --voir` | 20 dernières alertes |
| `python -m attacks.console [A1 … A5]` | console d'attaques (labo local) |
| `python -m tests.validation [vision plan ordres vie_privee attaques]` | tests de validation → `docs/indicateurs.md` |
| `python -m optim.publier_plan` | publier un plan à la main |

## Les 5 tâches du poste

| Tâche | Description | Homme | Cobot | RULA réf. |
|---|---|---|---|---|
| T1 | Prendre la pièce (bac bas) | 16 s | 18 s | 5 |
| T2 | Visser 4 vis | 14 s | 30 s | 3 |
| T3 | Contrôle visuel | 10 s | 10 s | 2 |
| T4 | Poser le carton en hauteur | 18 s | 16 s | 6 |
| T5 | Étiqueter | 10 s | 12 s | 2 |

## Structure

```
attacks/    console d'attaques A1–A5 (labo défensif local)
common/     connexion MQTT sécurisée (TLS + compte)
config/     mosquitto.conf, acl (secrets ignorés par Git)
control/    contrôleur du cobot + signature HMAC
db/         schéma SQLite et accès (pseudonymes, purge 30 j)
docs/       conception (PDF), tableau des indicateurs
hmi/        IHM Streamlit, interrupteur, journal de sécurité
optim/      optimiseur PuLP, Gantt, service
tests/      tests de validation
unity/      jumeau numérique (UR5e, usine, ouvrier)
vision/     MediaPipe, angles, RULA, service de posture
```

## Limites connues

- RULA « approché » : poignet, rotation et jambes ne sont pas mesurés par la caméra (valeurs par défaut) ;
  l'effort (charge, répétition) est fixé par tâche.
- Un attaquant muni du mot de passe du contrôleur ne peut pas faire **bouger** le cobot, mais peut l'**arrêter**
  (3 faux ordres → mode sûr) : la sûreté de l'ouvrier passe avant la production.
- Un arrêt de ~10 s après une attaque fait dépasser le takt sur ce cycle.
- Jumeau simulé : le passage à un vrai cobot ne change que `RecepteurCobot.cs`.
