"""J6 - Contrôleur : transforme le plan (plan/affectation) en ordres pour le cobot (cobot/cmd).
Travail EN DÉCALÉ (pour tenir le takt) : homme et cobot travaillent en même temps, chacun à son gabarit.
  amont = celui qui a T1 : pièce neuve -> son gabarit -> ses tâches -> TAMPON
  aval  = l'autre        : TAMPON -> son gabarit -> ses tâches -> sa sortie
Le cobot ne fait que SA partie ; l'ouvrier fait la sienne dans Unity (même règle, script Flux).
Il envoie UN ordre à la fois et attend que le cobot réponde « fini » sur cobot/etat avant le suivant.
Chaque tâche est MINUTÉE sur sa durée d_c (celle de l'optimiseur) et chaque passage de pièce sur PASSAGE :
la vitesse du bras et la durée du geste (visser, contrôler, étiqueter) sont réglées pour tomber juste."""
import json
import queue
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter
from control.signer import lire_cle, signer

VITESSE = 0.5          # fraction de la vitesse max du cobot (0 à 1)
ATTENTE_MAX = 10       # secondes : sans réponse du cobot, on le signale et on passe à l'ordre suivant
ATTENTE_TAMPON = 120   # secondes : le cobot peut attendre longtemps que l'ouvrier remplisse / vide le tampon
TACHES_PIECE = ["T1", "T2", "T3", "T5"]   # tâches faites SUR la pièce (T4 = le carton, à part)
TAKT = 60
VITESSE_AXES = 90      # °/s de chaque axe à speed = 1 (RecepteurCobot.vitesseMax)
# Durée de chaque tâche du cobot (d_c, mêmes valeurs que optim/optimiseur.py ; le plan reçu les remplace)
D_COBOT = {"T1": 18, "T2": 30, "T3": 10, "T4": 16, "T5": 12}
PASSAGE = 4            # secondes pour un passage de pièce (tampon, sortie), comme l'optimiseur
# Durée minimale de chaque geste dans Unity (CobotObjets.cs) ; les gestes de travail s'allongent pour tenir d_c
GESTE = {"prendre_bac": 0.2, "prendre_gabarit": 0.2, "prendre_tampon": 0.2, "prendre_carton": 0.2,
         "deposer_gabarit": 0.4, "deposer_tampon": 0.4, "deposer_sortie": 0.4, "poser_carton": 0.4,
         "visser": 5, "inspecter": 3, "etiqueter": 2}
TRAVAIL = {"visser", "inspecter", "etiqueter"}

# Une pose = les 6 angles du bras (J1 à J6, en degrés).
# Calculées sur le UR5e de la scène Usine (ErgoShare > Calculer / Vérifier les poses) : pince pointée vers le bas.
# Le cobot travaille à SON gabarit (à sa droite), jamais dans la zone des mains de l'ouvrier.
# J1 reste positif : la base tourne par le côté droit (bac, carton, sortie), jamais par-dessus l'ouvrier.
POSES = {
    "attente":          [57, -139, 120, -71, -90, 0],    # repliée au-dessus de sa zone
    "etabli":           [76, -106, 134, -118, -90, 0],   # 10 cm au-dessus de la pièce de SON gabarit
    "vissage":          [76, -94, 143, -138, -90, 0],    # sur la pièce de son gabarit (déposer, visser, étiqueter)
    "au_dessus_tampon": [20, -104, 127, -113, -90, 0],   # 15 cm au-dessus du tampon (calculé par ErgoShare > Calculer les poses)
    "tampon":           [20, -87, 139, -141, -90, 0],
    "au_dessus_sortie": [201, -130, 139, -99, -90, 0],
    "sortie":           [201, -113, 157, -134, -90, 0],
    "au_dessus_bac":    [153, -68, 113, -130, -90, 0],   # 25 cm au-dessus du bac (support à droite de l'établi)
    "bac_bas":          [153, -34, 114, -169, -90, 0],   # dans le bac, sur une pièce
    "au_dessus_carton": [192, -59, 111, -142, -90, 0],   # 20 cm au-dessus de son carton (support à côté du bac)
    "carton":           [192, -36, 108, -161, -90, 0],   # sur le carton (le saisir)
    "haut":             [231, -93, 52, -57, -89, 0],     # levée, à l'arrière (= -129°, pris par la droite)
    "etagere":          [270, -61, 36, -87, -87, 0],     # haute, vers la clôture du fond (= -90°, poser le carton)
}

# Ce que le cobot sait faire : chaque tâche = une suite de gestes (action, pose).
# Les 5 tâches : le cobot sait tout faire (l'optimiseur choisit lesquelles il prend, en mode normal ou fatigue).
GESTES = {
    "T1": [("approcher", "au_dessus_bac"), ("prendre_bac", "bac_bas"), ("remonter", "au_dessus_bac"),
           ("approcher", "etabli"), ("deposer_gabarit", "vissage"), ("degager", "etabli")],
    "T2": [("approcher", "etabli"), ("visser", "vissage"), ("degager", "etabli")],
    "T3": [("inspecter", "etabli")],                                     # caméra de la pince, 10 cm au-dessus
    "T4": [("approcher", "au_dessus_carton"), ("prendre_carton", "carton"), ("lever", "haut"),
           ("poser_carton", "etagere"), ("degager", "attente")],
    "T5": [("approcher", "etabli"), ("etiqueter", "vissage"), ("degager", "etabli")],
}

# Passages de la pièce (tâche « TR ») : il attend au-dessus de SON gabarit que le tampon soit prêt
TRANSFERTS = {
    "vers_tampon": [("approcher", "etabli"), ("prendre_gabarit", "vissage"), ("remonter", "etabli"),
                    ("attendre_place", "etabli"), ("approcher", "au_dessus_tampon"), ("deposer_tampon", "tampon"),
                    ("degager", "attente")],
    "du_tampon":   [("attendre_piece", "attente"), ("approcher", "au_dessus_tampon"), ("prendre_tampon", "tampon"),
                    ("remonter", "au_dessus_tampon"), ("approcher", "etabli"), ("deposer_gabarit", "vissage"),
                    ("degager", "etabli")],
    "vers_sortie": [("approcher", "etabli"), ("prendre_gabarit", "vissage"), ("remonter", "etabli"),
                    ("approcher", "au_dessus_sortie"), ("deposer_sortie", "sortie"), ("degager", "au_dessus_sortie")],
}
# S'il n'a QUE T1 sur la pièce : du bac directement au tampon (pas de détour par son gabarit)
T1_DIRECT = [("approcher", "au_dessus_bac"), ("prendre_bac", "bac_bas"), ("remonter", "au_dessus_bac"),
             ("attendre_place", "au_dessus_bac"), ("approcher", "au_dessus_tampon"), ("deposer_tampon", "tampon"),
             ("degager", "attente")]
ACTIONS_LONGUES = {"attendre_piece", "attendre_place"}   # réponse après ATTENTE_TAMPON au plus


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
    """Le cycle du cobot, selon son rôle : [(tâche, action, pose), …]."""
    mes_taches = [t for t in TACHES_PIECE if affectation.get(t) == "cobot"]
    taches_homme = [t for t in TACHES_PIECE if affectation.get(t) == "homme"]
    ordres = []
    def gestes(t, liste):
        return [(t, action, pose) for action, pose in liste]
    if mes_taches == ["T1"] and taches_homme:                # amont qui ne fait que T1 : bac -> tampon
        ordres += gestes("T1", T1_DIRECT[:3]) + gestes("TR", T1_DIRECT[3:])   # prendre (T1), puis le passage
    elif affectation.get("T1") == "cobot":                   # amont : pièce neuve -> ses tâches -> tampon (ou sortie)
        for t in mes_taches:
            ordres += gestes(t, GESTES[t])
        ordres += gestes("TR", TRANSFERTS["vers_tampon" if taches_homme else "vers_sortie"])
    elif mes_taches:                                         # aval : tampon -> ses tâches -> sortie
        ordres += gestes("TR", TRANSFERTS["du_tampon"])
        for t in mes_taches:
            ordres += gestes(t, GESTES[t])
        ordres += gestes("TR", TRANSFERTS["vers_sortie"])
    if affectation.get("T4") == "cobot":                     # le carton : à part, dans son cycle
        ordres += gestes("T4", GESTES["T4"])
    return ordres


def lire_durees(payload):
    """Durées d_c du plan (si présentes et plausibles), sinon celles par défaut. Plus le temps d'un passage."""
    d_c, passage = dict(D_COBOT), PASSAGE
    try:
        plan = json.loads(payload)
        for t, d in plan.get("d_c", {}).items():
            if t in d_c and isinstance(d, (int, float)) and 1 <= d <= 120:
                d_c[t] = float(d)
        if isinstance(plan.get("passage"), (int, float)) and 1 <= plan["passage"] <= 30:
            passage = float(plan["passage"])
    except (ValueError, TypeError, AttributeError):
        pass
    return d_c, passage


def mouvement(depuis, vers):
    """Secondes pour aller d'une pose à l'autre à speed = 1 (l'axe qui a le plus à tourner décide)."""
    return max(abs(a - b) for a, b in zip(POSES[depuis], POSES[vers])) / VITESSE_AXES


def minuter(ordres, d_c, passage=PASSAGE):
    """[(t, action, pose)] -> [(t, action, pose, speed, duree)] : chaque bloc de la même tâche dure d_c[t]
    (passage pour « TR »). Avec un geste de travail : on garde VITESSE et on allonge le geste ;
    sinon on règle la vitesse du bras. Renvoie aussi le temps de chaque bloc."""
    if not ordres:
        return [], []
    blocs, pose = [], ordres[-1][2]                     # le cycle recommence : on part de la dernière pose
    for t, action, cible in ordres:
        if not blocs or blocs[-1][0] != t:
            blocs.append((t, []))
        blocs[-1][1].append((action, cible, mouvement(pose, cible)))
        pose = cible
    sortie, bilan = [], []
    for t, liste in blocs:
        but = passage if t == "TR" else d_c.get(t, D_COBOT.get(t, 10))
        bouge = sum(m for _, _, m in liste)
        fixe = sum(GESTE.get(a, 0) for a, _, _ in liste)
        travail = [a for a, _, _ in liste if a in TRAVAIL]
        vitesse, rallonge = VITESSE, 0.0
        if travail and but - fixe - bouge / VITESSE >= 0:
            rallonge = but - fixe - bouge / VITESSE           # le bras va à VITESSE, le geste prend le reste
        elif but - fixe > 0 and bouge > 0:
            vitesse = min(1.0, max(0.05, bouge / (but - fixe)))   # le bras va juste assez vite (ou lentement)
        else:
            vitesse = 1.0
        premier = travail[0] if travail else None           # le geste de travail qui prend la rallonge
        for action, cible, _ in liste:
            duree = GESTE.get(action, 0)
            if action == premier:
                duree, premier = duree + rallonge, None
            sortie.append((t, action, cible, round(vitesse, 3), round(duree, 2)))
        bilan.append((t, (bouge / vitesse if bouge else 0) + fixe + rallonge, but))
    return sortie, bilan


def main():
    boite = queue.Queue()                              # le fil MQTT dépose, la boucle principale traite
    client = connecter("controleur")
    client.on_message = lambda c, u, msg: boite.put((msg.topic, msg.payload))
    client.subscribe([("plan/affectation", 1), ("cobot/etat", 1)])

    cle = lire_cle()                # clé HMAC secrète (config/hmac.key)
    seq = int(time.time() * 1000)   # en millisecondes : toujours plus grand après un redémarrage (anti-rejeu)
    affectation, file = None, []    # plan en cours, gestes restant dans ce cycle
    d_c, passage = dict(D_COBOT), PASSAGE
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
                    affectation = plan                                 # l'ordre en cours se termine d'abord
                    d_c, passage = lire_durees(payload)
                    file, bilan = minuter(ordres_du_plan(plan), d_c, passage)
                    total = sum(x for _, x, _ in bilan)
                    print("Nouveau plan : cobot =", [t for t, qui in plan.items() if qui == "cobot"])
                    print("  cycle du cobot : " + ", ".join(f"{t} {x:.0f} s" for t, x, _ in bilan) +
                          f"  = {total:.0f} s " + ("(sous le takt)" if total <= TAKT else f"(DÉPASSE le takt de {TAKT} s)"))
            elif topic == "cobot/etat" and lire_etat(payload) == attendu:
                attendu = None                                         # le cobot a fini : ordre suivant

            if attendu is not None and time.monotonic() - envoye_a > delai:
                print(f"Pas de réponse du cobot pour l'ordre {attendu} : ordre suivant")
                attendu = None

            if attendu is None and affectation:
                if not file:
                    file, _ = minuter(ordres_du_plan(affectation), d_c, passage)   # cycle fini : on recommence
                if file:
                    tache, action, pose, vitesse, duree = file.pop(0)
                    seq += 1
                    ordre = {"seq": seq, "ts": time.time(), "task": tache, "action": action,
                             "target": POSES[pose], "speed": vitesse, "duree": duree}
                    client.publish("cobot/cmd", signer(ordre, cle), qos=1)   # ordre SIGNÉ
                    prevu = 180 / (VITESSE_AXES * vitesse) + duree        # pire trajet (180°) + geste
                    delai = prevu + (ATTENTE_TAMPON if action in ACTIONS_LONGUES else ATTENTE_MAX)
                    attendu, envoye_a = seq, time.monotonic()
                    print(f"-> ordre {seq} : {tache} {action} ({pose}, vitesse {vitesse:.2f}, geste {duree:.1f} s)")
    except KeyboardInterrupt:
        pass
    finally:
        client.loop_stop()
        client.disconnect()


if __name__ == "__main__":
    main()
