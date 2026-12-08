"""J6 - Contrôleur : transforme le plan (plan/affectation) en ordres pour le cobot (cobot/cmd).
Un cycle = T1, T2… T5 dans l'ordre, une seule pièce : chaque tâche est faite par celui que le plan désigne.
Tâche du cobot : ses gestes. Tâche de l'homme : le cobot reçoit « attendre » (replié) pendant d_h secondes.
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

# Durée de chaque tâche faite par l'homme (d_h, mêmes valeurs que optim/optimiseur.py), en secondes
DUREES_HOMME = {"T1": 16, "T2": 14, "T3": 10, "T4": 18, "T5": 10}

# Une pose = les 6 angles du bras (J1 à J6, en degrés).
# Calculées sur le UR5e de la scène Usine (ErgoShare > Calculer / Vérifier les poses) : pince pointée vers le bas.
# Une seule pièce, dans le gabarit de l'ouvrier : le cobot n'y vient que pendant SES tâches (l'ouvrier a reculé).
# J1 reste entre 0° et 270° : la base tourne toujours par le côté droit (bac, carton), jamais par-dessus l'ouvrier.
POSES = {
    "attente":          [57, -139, 120, -71, -90, 0],    # repliée à droite, hors du gabarit (pendant les tâches de l'homme)
    "etabli":           [2, -81, 111, -119, -90, 0],     # 10 cm au-dessus de la pièce du gabarit
    "vissage":          [2, -74, 116, -132, -90, 0],     # sur la pièce (déposer, visser, étiqueter)
    "au_dessus_bac":    [153, -68, 113, -130, -90, 0],   # 25 cm au-dessus du bac (support à droite de l'établi)
    "bac_bas":          [153, -38, 110, -155, -90, 0],   # dans le bac, sur une pièce
    "au_dessus_carton": [192, -59, 111, -142, -90, 0],   # 20 cm au-dessus de son carton (support à côté du bac)
    "carton":           [192, -36, 108, -161, -90, 0],   # sur le carton (le saisir)
    "haut":             [231, -93, 52, -57, -89, 0],     # levée, à l'arrière (= -129°, pris par la droite)
    "etagere":          [270, -61, 36, -87, -87, 0],     # haute, vers la clôture du fond (= -90°, poser le carton)
}

# Ce que le cobot sait faire : chaque tâche = une suite de gestes (action, pose).
# Les 5 tâches : le cobot sait tout faire (l'optimiseur choisit lesquelles il prend).
GESTES = {
    "T1": [("approcher", "au_dessus_bac"), ("prendre", "bac_bas"), ("remonter", "au_dessus_bac"),
           ("approcher", "etabli"), ("deposer", "vissage"), ("degager", "attente")],
    "T2": [("approcher", "etabli"), ("visser", "vissage"), ("degager", "attente")],
    "T3": [("approcher", "etabli"), ("inspecter", "etabli"), ("degager", "attente")],   # caméra de la pince, 10 cm au-dessus
    "T4": [("approcher", "au_dessus_carton"), ("prendre", "carton"), ("lever", "haut"), ("poser", "etagere"),
           ("degager", "attente")],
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
    """Les ordres d'un cycle, dans l'ordre T1, T2… : (tâche, action, pose, durée).
    Tâche du cobot = ses gestes (durée 0) ; tâche de l'homme = le cobot attend, replié, pendant d_h."""
    ordres = []
    for t in sorted(affectation):
        if affectation[t] == "cobot":
            ordres += [(t, action, pose, 0) for action, pose in GESTES[t]]
        else:
            ordres.append((t, "attendre", "attente", DUREES_HOMME.get(t, 10)))
    return ordres


def main():
    boite = queue.Queue()                              # le fil MQTT dépose, la boucle principale traite
    client = connecter("controleur")
    client.on_message = lambda c, u, msg: boite.put((msg.topic, msg.payload))
    client.subscribe([("plan/affectation", 1), ("cobot/etat", 1)])

    seq = int(time.time())          # numéro d'ordre : part de l'heure, donc toujours plus grand après un redémarrage (utile au J7)
    affectation, file = None, []    # plan en cours, gestes restant dans ce cycle
    attendu, envoye_a, delai = None, 0.0, ATTENTE_MAX   # seq de l'ordre en cours, heure d'envoi, temps de réponse permis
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

            if attendu is not None and time.monotonic() - envoye_a > delai:
                print(f"Pas de réponse du cobot pour l'ordre {attendu} : ordre suivant")
                attendu = None

            if attendu is None and affectation:
                if not file:
                    file = ordres_du_plan(affectation)                 # cycle fini : on recommence
                if file:
                    tache, action, pose, duree = file.pop(0)
                    seq += 1
                    ordre = {"seq": seq, "ts": time.time(), "task": tache, "action": action,
                             "target": POSES[pose], "speed": VITESSE, "duree": duree}
                    client.publish("cobot/cmd", json.dumps(ordre), qos=1)
                    attendu, envoye_a, delai = seq, time.monotonic(), duree + ATTENTE_MAX
                    qui = f"homme, {duree} s" if action == "attendre" else pose
                    print(f"-> ordre {seq} : {tache} {action} ({qui})")
    except KeyboardInterrupt:
        pass
    finally:
        client.loop_stop()
        client.disconnect()


if __name__ == "__main__":
    main()
