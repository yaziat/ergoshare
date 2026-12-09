"""Connexion MQTT sécurisée, commune à tous les services ErgoShare : TLS + compte + mot de passe."""
import os
import ssl
from pathlib import Path

import paho.mqtt.client as mqtt

RACINE = Path(__file__).resolve().parent.parent
CA = RACINE / "config" / "certs" / "ca.crt"       # le certificat PUBLIC de l'autorité (jamais ca.key)
HOTE, PORT = "localhost", 8883


def _connecte(client, userdata, flags, reason_code, properties):
    if reason_code.is_failure:
        print("Broker : connexion REFUSÉE ->", reason_code)
    else:
        print("Broker : connecté en TLS (compte", userdata, ")")


def connecter(compte, role=None):
    """Connecte le service `compte` au broker. Le mot de passe vient d'une variable d'environnement,
    JAMAIS du code : ERGO_<COMPTE>_PASS (ex. ERGO_VISION_PASS).
    `role` distingue deux programmes du même compte (ex. hmi journal + hmi interrupteur) :
    deux clients au même identifiant se déconnecteraient l'un l'autre."""
    variable = f"ERGO_{compte.upper()}_PASS"
    mot_de_passe = os.environ.get(variable)
    if not mot_de_passe:
        raise SystemExit(f"Variable {variable} absente : définis-la dans le terminal avant de lancer.")
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"ergo-{compte}" + (f"-{role}" if role else ""), userdata=compte)
    client.username_pw_set(compte, mot_de_passe)
    client.tls_set(ca_certs=str(CA), cert_reqs=ssl.CERT_REQUIRED)   # vérifie que c'est NOTRE broker
    client.on_connect = _connecte
    client.connect(HOTE, PORT)
    client.loop_start()                       # un fil en arrière-plan gère le réseau
    return client