"""J6 - Contrôleur : transforme le plan (plan/affectation) en ordres pour le cobot (cobot/cmd).
Il envoie UN ordre à la fois et attend que le cobot réponde « fini » sur cobot/etat avant le suivant."""
import json
import queue
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter

VITESSE = 0.5          # fraction de la vitesse max du cobot (0 à 1)
ATTENTE_MAX = 10       # secondes : sans réponse du cobot, on le signale et on passe à l'ordre suivant

# Une pose = les 6 angles du bras (J1 à J6, en degrés).
# PROVISOIRE : on les règle à l'étape 5 dans Unity (pavé 1-6 + flèches, on note les angles affichés).
POSES = {
    "attente":       [0, -110, 100, -80, -90, 0],
    "au_dessus_bac": [60, -100, 90, -80, -90, 0],
    "bac_bas":       [60, -60, 110, -140, -90, 0],
    "etabli":        [0, -80, 95, -105, -90, 0],
    "vissage":       [0, -75, 100, -115, -90, 90],
    "haut":          [-60, -130, 60, -20, -90, 0],
    "etagere":       [-60, -120, 40, -10, -90, 0],
}

# Ce que le cobot sait faire : chaque tâche = une suite de gestes (action, pose).
# T3 (contrôle visuel) et T5 (étiqueter) n'y sont pas : l'optimiseur ne les donne jamais au cobot.
GESTES = {
    "T1": [("approcher", "au_dessus_bac"), ("prendre", "bac_bas"), ("remonter", "au_dessus_bac"), ("deposer", "etabli")],
    "T2": [("approcher", "etabli"), ("visser", "vissage"), ("degager", "attente")],
    "T4": [("prendre", "etabli"), ("lever", "haut"), ("poser", "etagere"), ("degager", "attente")],
}


def lire_plan(payload):
    """Ne jamais croire un message : JSON valide, valeurs homme / cobot, tâches du cobot connues."""
    try:
        affectation = json.loads(payload)["affectation"]
    except (ValueError, KeyError, TypeError):
        return None
    if not isinstance(affectation, dict):
        return None
    for tache, qui in affectation.items():
        if qui not in ("homme", "cobot"):
            return None
        if qui == "cobot" and tache not in GESTES:     # le plan demande au cobot une tâche qu'il ne sait pas faire
            return None
    return affectation


def lire_etat(payload):
    """Réponse du cobot : {"seq": n, "etat": "fini"} -> n, sinon None."""
    try:
        etat = json.loads(payload)
        seq = etat["seq"]
    except (ValueError, KeyError, TypeError):
        return None
    return seq if isinstance(seq, int) and etat.get("etat") == "fini" else None


def ordres_du_plan(affectation):
    """Les gestes d'un cycle, dans l'ordre T1, T2… : seulement les tâches données au cobot."""
    return [(t, action, pose) for t in sorted(affectation) if affectation[t] == "cobot"
            for action, pose in GESTES[t]]


def main():
    boite = queue.Queue()                              # le fil MQTT dépose, la boucle principale traite
    client = connecter("controleur")
    client.on_message = lambda c, u, msg: boite.put((msg.topic, msg.payload))
    client.subscribe([("plan/affectation", 1), ("cobot/etat", 1)])

    seq = int(time.time())          # numéro d'ordre : part de l'heure, donc toujours plus grand après un redémarrage (utile au J7)
    affectation, file = None, []    # plan en cours, gestes restant dans ce cycle
    attendu, envoye_a = None, 0.0   # seq de l'ordre en cours, heure d'envoi
    print("En attente d'un plan sur plan/affectation… (Ctrl+C pour quitter)")
    try:
        while True:
            try:
                topic, payload = boite.get(timeout=0.2)    # timeout : Ctrl+C reste possible sous Windows
            except queue.Empty:
                topic = None

            if topic == "plan/affectation":
                plan = lire_plan(payload)
                if plan is None:
                    print("Plan refusé : format invalide ou tâche inconnue")
                else:
                    affectation, file = plan, ordres_du_plan(plan)    # l'ordre en cours se termine d'abord
                    print("Nouveau plan : cobot =", [t for t, qui in plan.items() if qui == "cobot"])
            elif topic == "cobot/etat" and lire_etat(payload) == attendu:
                attendu = None                                         # le cobot a fini : ordre suivant

            if attendu is not None and time.monotonic() - envoye_a > ATTENTE_MAX:
                print(f"Pas de réponse du cobot pour l'ordre {attendu} : ordre suivant")
                attendu = None

            if attendu is None and affectation:
                if not file:
                    file = ordres_du_plan(affectation)                 # cycle fini : on recommence
                if file:
                    tache, action, pose = file.pop(0)
                    seq += 1
                    ordre = {"seq": seq, "ts": time.time(), "task": tache, "action": action,
                             "target": POSES[pose], "speed": VITESSE}
                    client.publish("cobot/cmd", json.dumps(ordre), qos=1)
                    attendu, envoye_a = seq, time.monotonic()
                    print(f"-> ordre {seq} : {tache} {action} ({pose})")
    except KeyboardInterrupt:
        pass
    finally:
        client.loop_stop()
        client.disconnect()


if __name__ == "__main__":
    main()
