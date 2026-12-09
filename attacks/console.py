"""J7 - Console d'attaques : LABO LOCAL DÉFENSIF (notre broker, notre jumeau, ce PC uniquement).
Rejoue les 5 attaques de la conception et vérifie, pour chacune, quelle barrière la bloque.
  A1 faux ordre             -> ACL du broker, puis signature HMAC (même avec un mot de passe volé)
  A2 rejeu d'un vrai ordre  -> anti-rejeu (seq déjà vu, ordre trop vieux)
  A3 ordre dangereux        -> limites (même SIGNÉ : cas d'un contrôleur compromis)
  A4 écoute du réseau       -> TLS + comptes : aucune connexion en clair ni anonyme
  A5 copie de la base       -> pseudonymes, aucune image : la copie ne révèle personne
Usage :  python -m attacks.console              (les 5)
         python -m attacks.console A2 A4        (au choix)
Mots de passe (jamais dans le code) : ERGO_HMI_PASS (pour observer)
et ERGO_CONTROLEUR_PASS (le mot de passe « volé » de A1b, A2, A3).
Pour voir les attaques PASSER : décocher « Protection » sur OrderVerifier dans Unity, puis relancer."""
import json
import os
import queue
import re
import socket
import sqlite3
import ssl
import sys
import threading
import time
from pathlib import Path

import paho.mqtt.client as mqtt

RACINE = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(RACINE))
from common.mqtt_securise import CA, HOTE, PORT
from control.signer import lire_cle, signer

ATTENTE = 3.0                                   # secondes pour voir arriver l'alerte du cobot
POSE_OK = [57, -139, 120, -71, -90, 0]          # pose « attente » du contrôleur : un ordre normal
BOITE = queue.Queue()                           # tout ce que l'observateur voit : (heure, topic, texte)


# ---------- connexions ----------

def connexion(compte, nom, tls=True, port=PORT, mdp=None):
    """Client MQTT avec un identifiant À PART (attaque-…) : le vrai service n'est pas déconnecté.
    Renvoie (client, None) si le broker accepte, (None, raison) sinon."""
    if mdp is None and compte:
        mdp = os.environ.get(f"ERGO_{compte.upper()}_PASS")
        if not mdp:
            return None, f"variable ERGO_{compte.upper()}_PASS absente"
    c = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"attaque-{nom}")
    if compte:
        c.username_pw_set(compte, mdp)
    if tls:
        c.tls_set(ca_certs=str(CA), cert_reqs=ssl.CERT_REQUIRED)
    reponse, pret = {}, threading.Event()
    def connecte(cl, u, flags, rc, prop):
        reponse["rc"] = rc
        pret.set()
    c.on_connect = connecte
    try:
        c.connect(HOTE, port, keepalive=10)
    except (OSError, ssl.SSLError) as e:
        return None, f"connexion impossible ({type(e).__name__})"
    c.loop_start()
    if not pret.wait(5) or reponse["rc"].is_failure:
        c.loop_stop()
        return None, f"refusée par le broker ({reponse.get('rc', 'pas de réponse')})"
    return c, None


ALERTES_VUES = []                               # types de TOUTES les alertes vues (pour le mode sûr)


def noter(cl, u, m):
    BOITE.put((time.time(), m.topic, m.payload))
    if m.topic == "securite/alerte":
        try:
            ALERTES_VUES.append(json.loads(m.payload).get("type"))
        except ValueError:
            pass


def observateur():
    """Compte HMI (lecture seule) : écoute les ordres du cobot et ses alertes."""
    c, err = connexion("hmi", "observateur")
    if c is None:
        return None, err
    c.on_message = noter
    c.subscribe([("cobot/cmd", 1), ("securite/alerte", 1)])
    time.sleep(0.5)
    return c, None


def attendre(topic, depuis, delai=ATTENTE, test=lambda texte: True):
    """Premier message sur `topic` arrivé après `depuis` et qui passe `test`, sinon None."""
    fin = time.time() + delai
    while time.time() < fin:
        try:
            t, sujet, texte = BOITE.get(timeout=0.2)
        except queue.Empty:
            continue
        if t >= depuis and sujet == topic and test(texte):
            return texte
    return None


def alerte(depuis, types):
    """Le cobot a-t-il publié une alerte d'un de ces types ? -> (type, détail) ou None."""
    def bon(texte):
        try:
            return json.loads(texte).get("type") in types
        except ValueError:
            return False
    texte = attendre("securite/alerte", depuis, test=bon)
    return (json.loads(texte)["type"], json.loads(texte)["detail"]) if texte else None


def ordre(**change):
    """Un ordre bien formé, comme celui du contrôleur ; `change` modifie des champs."""
    o = {"seq": int(time.time() * 1000), "ts": time.time(), "task": "ATTAQUE", "action": "approcher",
         "target": POSE_OK, "speed": 0.5, "duree": 0}
    o.update(change)
    return o


# ---------- les 5 attaques : chacune renvoie une liste de (essai, bloqué ?, preuve) ----------

def a1(obs):
    res = []
    # A1a : un compte qui n'a PAS le droit d'écrire les ordres (HMI) envoie un faux ordre
    debut = time.time()
    obs.publish("cobot/cmd", json.dumps(ordre()), qos=1)
    vu = attendre("cobot/cmd", debut, delai=2, test=lambda t: b"ATTAQUE" in t)
    res.append(("A1a faux ordre depuis le compte HMI", vu is None,
                "ACL : le broker ne l'a transmis à personne" if vu is None else "le broker l'a transmis !"))
    # A1b : mot de passe du contrôleur volé, mais PAS la clé HMAC
    pirate, err = connexion("controleur", "a1")
    if pirate is None:
        return res + [("A1b faux ordre avec mot de passe volé", None, err)]
    for nom, message in (("sans signature", json.dumps(ordre())),
                         ("signature inventée", json.dumps(ordre())[:-1] + ',"sig":"' + "ab" * 32 + '"}')):
        debut = time.time()
        pirate.publish("cobot/cmd", message, qos=1)
        a = alerte(debut, {"signature"})
        res.append((f"A1b faux ordre, mot de passe volé, {nom}", a is not None,
                    f"alerte {a[0]} : {a[1]}" if a else "aucune alerte : le cobot l'a accepté !"))
        time.sleep(0.5)
    pirate.disconnect()
    return res


def a2(obs):
    pirate, err = connexion("controleur", "a2")
    if pirate is None:
        return [("A2 rejeu d'un vrai ordre", None, err)]
    print("   A2 : j'attends un VRAI ordre du contrôleur sur cobot/cmd (le contrôleur doit tourner)…")
    vrai = attendre("cobot/cmd", time.time(), delai=30, test=lambda t: b'"sig"' in t and b"ATTAQUE" not in t)
    if vrai is None:
        pirate.disconnect()
        return [("A2 rejeu d'un vrai ordre", None, "aucun ordre capturé en 30 s : lance le contrôleur")]
    time.sleep(3)                                # l'ordre a maintenant plus de 2 s
    debut = time.time()
    pirate.publish("cobot/cmd", vrai, qos=1)     # les MÊMES octets, signature valide comprise
    a = alerte(debut, {"rejeu"})
    pirate.disconnect()
    return [("A2 rejeu d'un vrai ordre signé (3 s plus tard)", a is not None,
             f"alerte {a[0]} : {a[1]}" if a else "aucune alerte : le cobot l'a rejoué !")]


def a3(obs):
    pirate, err = connexion("controleur", "a3")
    if pirate is None:
        return [("A3 ordre dangereux", None, err)]
    try:
        cle = lire_cle()                          # cas le pire : le contrôleur lui-même est compromis
    except OSError:
        pirate.disconnect()
        return [("A3 ordre dangereux", None, "config/hmac.key illisible")]
    res = []
    for nom, o in (("vitesse x3", ordre(speed=3.0)),
                   ("base tournée vers l'opérateur (J1 = -90°)", ordre(target=[-90, -139, 120, -71, -90, 0])),
                   ("coude hors limite (J3 = 200°)", ordre(target=[57, -139, 200, -71, -90, 0]))):
        debut = time.time()
        pirate.publish("cobot/cmd", signer(o, cle), qos=1)
        a = alerte(debut, {"limites", "surete"})
        res.append((f"A3 ordre SIGNÉ mais dangereux : {nom}", a is not None,
                    f"alerte {a[0]} : {a[1]}" if a else "aucune alerte : le cobot l'a exécuté !"))
        time.sleep(0.5)
    pirate.disconnect()
    return res


def port_ouvert(port):
    with socket.socket() as s:
        s.settimeout(2)
        return s.connect_ex(("127.0.0.1", port)) == 0


def a4(obs):
    if not port_ouvert(PORT):                    # sinon tout serait « refusé »… parce que personne n'écoute
        return [("A4 écoute du réseau", None, "broker arrêté : lance Mosquitto d'abord")]
    res = []
    # 1) parler MQTT EN CLAIR au port TLS : le broker attend une poignée de main TLS
    c, err = connexion(None, "a4-clair", tls=False)
    res.append(("A4 connexion en clair sur le port 8883", c is None, err or "acceptée en clair !"))
    if c: c.disconnect()
    # 2) le port MQTT classique 1883 (non chiffré) : personne n'écoute
    ouvert = port_ouvert(1883)
    res.append(("A4 port en clair 1883", not ouvert, "fermé : aucun service non chiffré" if not ouvert else "OUVERT !"))
    # 3) TLS mais sans compte (anonyme), puis avec un mauvais mot de passe
    for nom, compte, mdp in (("anonyme", None, None), ("mauvais mot de passe", "controleur", "devine123")):
        c, err = connexion(compte, f"a4-{nom[:4]}", mdp=mdp)
        res.append((f"A4 connexion TLS {nom}", c is None, err or "acceptée !"))
        if c: c.disconnect()
    return res


def a5(obs):
    res = []
    donnees = RACINE / "data"
    images = [p.name for p in donnees.rglob("*") if p.suffix.lower() in (".jpg", ".jpeg", ".png", ".bmp", ".mp4", ".avi")]
    res.append(("A5 fichiers image dans data/", not images, "aucun" if not images else f"{len(images)} trouvés !"))
    base = donnees / "ergoshare.db"
    if not base.exists():
        return res + [("A5 copie de la base", None, "data/ergoshare.db absente")]
    con = sqlite3.connect(f"file:{base}?mode=ro", uri=True)      # lecture seule : on regarde ce qu'un voleur obtiendrait
    try:
        pseudos = [p for (p,) in con.execute("SELECT DISTINCT pseudo FROM mesure")]
        mauvais = [p for p in pseudos if not re.fullmatch(r"OP-[0-9A-F]{4}", p or "")]
        res.append(("A5 identités dans la base", not mauvais,
                    f"{len(pseudos)} pseudonyme(s) OP-XXXX, aucun nom" if not mauvais else f"non pseudonymisés : {mauvais}"))
        blobs = sum(con.execute(f"SELECT COUNT(*) FROM {t} WHERE " +
                                " OR ".join(f"typeof({c})='blob'" for c in colonnes(con, t))).fetchone()[0]
                    for t in ("mesure", "plan", "ordre", "alerte", "tache"))
        res.append(("A5 images cachées dans la base (BLOB)", blobs == 0, "aucune" if blobs == 0 else f"{blobs} BLOB !"))
        vieux = con.execute("SELECT COUNT(*) FROM mesure WHERE ts < ?", (time.time() - 30 * 86400,)).fetchone()[0]
        res.append(("A5 mesures de plus de 30 jours", vieux == 0, "purgées" if vieux == 0 else f"{vieux} à purger"))
    finally:
        con.close()
    return res


def colonnes(con, table):
    return [ligne[1] for ligne in con.execute(f"PRAGMA table_info({table})")]


ATTAQUES = {"A1": a1, "A2": a2, "A3": a3, "A4": a4, "A5": a5}


def main():
    choix = [a.upper() for a in sys.argv[1:]] or list(ATTAQUES)
    inconnues = [a for a in choix if a not in ATTAQUES]
    if inconnues:
        sys.exit(f"Attaques inconnues : {inconnues} (au choix : {' '.join(ATTAQUES)})")
    obs, err = observateur() if any(a in choix for a in ("A1", "A2", "A3")) else (None, None)
    if err:
        print(f"Observateur indisponible ({err}) : A1, A2, A3 ne peuvent pas être vérifiées.")
    resultats = []
    for nom in choix:
        print(f"-> {nom}…")
        if nom in ("A1", "A2", "A3") and obs is None:
            resultats.append((nom, None, "observateur indisponible"))
            continue
        resultats += ATTAQUES[nom](obs)
    if obs:
        time.sleep(1)                               # réponse à incident : le cobot est-il passé en mode sûr ?
        n = sum(1 for t in ALERTES_VUES if t in ("signature", "rejeu", "limites", "surete", "format"))
        if n >= 3:
            sur = "mode_sur" in ALERTES_VUES
            resultats.append((f"Attaque répétée ({n} refus) -> réponse à incident", sur,
                              "cobot en MODE SÛR : bras replié, tout refusé" if sur
                              else "pas de mode sûr : le cobot continue comme si de rien n'était !"))
        obs.loop_stop()
        obs.disconnect()

    print("\n=== Résultat ===")
    for essai, bloque, preuve in resultats:
        etat = "BLOQUÉE " if bloque else "NON TESTÉE" if bloque is None else "PASSÉE  "
        print(f"[{etat}] {essai}  ->  {preuve}")
    faites = [r for r in resultats if r[1] is not None]
    print(f"\n{sum(1 for r in faites if r[1])}/{len(faites)} attaques bloquées"
          + (f" ({len(resultats) - len(faites)} non testée(s))" if len(faites) < len(resultats) else ""))
    if "mode_sur" in ALERTES_VUES:
        print("Le cobot attend le superviseur : python -m hmi.interrupteur rearmer")


if __name__ == "__main__":
    main()
