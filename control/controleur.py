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
# Calculées (cinématique du UR5e de la scène Usine) : la pince arrive à < 2,5 cm de la cible, pointée vers le bas.
POSES = {
    "attente":       [0, -110, 100, -80, -90, 0],     # repliée au-dessus de l'établi
    "etabli":        [2, -80, 109, -117, -90, 0],     # 10 cm au-dessus des pièces de l'établi
    "vissage":       [2, -72, 114, -128, -90, 0],     # sur la pièce (visser)
    "au_dessus_bac": [153, -68, 113, -130, -90, 0],   # 25 cm au-dessus du bac (support à droite de l'établi)
    "bac_bas":       [153, -38, 110, -155, -90, 0],   # dans le bac, sur une pièce
    "haut":          [-129, -93, 52, -57, -89, 0],    # levée, à l'arrière, loin de l'ouvrier
    "etagere":       [-90, -61, 36, -87, -87, 0],     # haute, vers la clôture du fond (poser le carton)
}

# Ce que le cobot sait faire : chaque tâche = une suite de gestes (action, pose).
# Les 5 tâches : le cobot sait tout faire (l'optimiseur choisit lesquelles il prend).
GESTES = {
    "T1": [("approcher", "au_dessus_bac"), ("prendre", "bac_bas"), ("remonter", "au_dessus_bac"), ("deposer", "etabli")],
    "T2": [("approcher", "etabli"), ("visser", "vissage"), ("degager", "attente")],
    "T3": [("approcher", "etabli"), ("inspecter", "vissage"), ("degager", "attente")],
    "T4": [("prendre", "etabli"), ("lever", "haut"), ("poser", "etagere"), ("degager", "attente")],
    "T5": [("approcher", "etabli"), ("etiqueter", "vissage"), ("degager", "attente")],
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
