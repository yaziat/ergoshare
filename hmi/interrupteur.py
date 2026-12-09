"""J7 - Commandes du superviseur au cobot, depuis la HMI (en attendant l'écran Streamlit du J8).
Usage :  python -m hmi.interrupteur off       (démo : les attaques passent)
         python -m hmi.interrupteur on        (normal : les attaques sont bloquées)
         python -m hmi.interrupteur rearmer   (après une attaque : sortir le cobot du mode sûr)
Seul le compte HMI peut écrire sur hmi/commande (ACL). Le cobot confirme par une alerte « protection ».
Mot de passe : ERGO_HMI_PASS (jamais dans le code)."""
import json
import queue
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter


def envoyer(client, commande, confirmation, attente=3.0):
    """Envoie la commande, puis attend l'alerte de confirmation du cobot. Renvoie son message, ou None."""
    boite = queue.Queue()
    client.on_message = lambda c, u, m: boite.put(m.payload)
    client.subscribe("securite/alerte", qos=1)
    time.sleep(0.3)
    client.publish("hmi/commande", json.dumps({**commande, "ts": time.time()}), qos=1)
    fin = time.time() + attente
    while time.time() < fin:
        try:
            alerte = json.loads(boite.get(timeout=0.2))
        except (queue.Empty, ValueError):
            continue
        if alerte.get("type") == confirmation:
            return alerte.get("detail")
    return None


def changer_protection(client, active):
    return envoyer(client, {"commande": "protection", "valeur": active}, "protection")


def rearmer(client):
    return envoyer(client, {"commande": "rearmer"}, "rearmement")


def main():
    choix = sys.argv[1].lower() if len(sys.argv) == 2 else ""
    if choix not in ("on", "off", "rearmer"):
        sys.exit("Usage : python -m hmi.interrupteur on|off|rearmer")
    client = connecter("hmi", "interrupteur")
    time.sleep(0.5)
    reponse = rearmer(client) if choix == "rearmer" else changer_protection(client, choix == "on")
    client.loop_stop()
    client.disconnect()
    if reponse:
        print("Cobot :", reponse)
    else:
        print("Pas de confirmation du cobot (Unity en Play ? déjà dans cet état ?)")


if __name__ == "__main__":
    main()
