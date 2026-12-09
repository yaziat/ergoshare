"""J7 - Interrupteur de protection du cobot, depuis la HMI (en attendant l'écran Streamlit du J8).
Usage :  python -m hmi.interrupteur off     (démo : les attaques passent)
         python -m hmi.interrupteur on      (normal : les attaques sont bloquées)
Seul le compte HMI peut écrire sur hmi/commande (ACL). Le cobot confirme par une alerte « protection ».
Mot de passe : ERGO_HMI_PASS (jamais dans le code)."""
import json
import queue
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter


def changer_protection(client, active, attente=3.0):
    """Envoie la commande, puis attend la confirmation du cobot. Renvoie son message, ou None."""
    boite = queue.Queue()
    client.on_message = lambda c, u, m: boite.put(m.payload)
    client.subscribe("securite/alerte", qos=1)
    time.sleep(0.3)
    commande = {"commande": "protection", "valeur": active, "ts": time.time()}
    client.publish("hmi/commande", json.dumps(commande), qos=1)
    fin = time.time() + attente
    while time.time() < fin:
        try:
            alerte = json.loads(boite.get(timeout=0.2))
        except (queue.Empty, ValueError):
            continue
        if alerte.get("type") == "protection":
            return alerte.get("detail")
    return None


def main():
    if len(sys.argv) != 2 or sys.argv[1].lower() not in ("on", "off"):
        sys.exit("Usage : python -m hmi.interrupteur on|off")
    active = sys.argv[1].lower() == "on"
    client = connecter("hmi")
    time.sleep(0.5)
    reponse = changer_protection(client, active)
    client.loop_stop()
    client.disconnect()
    if reponse:
        print("Cobot :", reponse)
    else:
        print("Pas de confirmation du cobot (Unity en Play ? protection déjà dans cet état ?)")


if __name__ == "__main__":
    main()
