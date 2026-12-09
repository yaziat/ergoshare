import atexit
import time
from pathlib import Path
import cv2
import mediapipe as mp
from mediapipe.tasks import python as mt
from mediapipe.tasks.python import vision
from angles import angle, inclinaison
from rula import score_rula
from mesure import MesureTache
import sys
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))   # pour trouver le dossier db/
from db import store
import math
from collections import deque
import re
import json
from common.mqtt_securise import connecter

MODELE = str(Path(__file__).parent / "models" / "pose_landmarker_full.task")   # à côté du script
VISIBLE = 0.6                      # sous ce score, un point n'est pas fiable

# Numéros MediaPipe des points utiles : (gauche, droite)
EPAULE, COUDE, POIGNET, HANCHE, OREILLE = (11, 12), (13, 14), (15, 16), (23, 24), (7, 8)


def milieu(a, b):
    return ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)


def milieu_3d(monde, a, b):
    return [(getattr(monde[a], k) + getattr(monde[b], k)) / 2 for k in "xyz"]


def vue_de_face(points):
    """Où est le nez entre les 2 oreilles ? t = 0,5 : bien de face ; t < 0 ou t > 1 : de profil.
    Entre les deux (trois-quarts) : on ne sait pas -> None, on garde la vue actuelle."""
    og, od = points[7].x, points[8].x
    if abs(od - og) < 0.02:
        return False                                      # oreilles superposées = profil
    t = (points[0].x - og) / (od - og)
    if 0.25 <= t <= 0.75:
        return True
    if t < 0 or t > 1:
        return False
    return None


def penche_3d(monde):
    """Penché du buste PAR RAPPORT AUX CUISSES (3D) : ne dépend pas de l'inclinaison de la caméra."""
    e, h, g = milieu_3d(monde, 11, 12), milieu_3d(monde, 23, 24), milieu_3d(monde, 25, 26)  # épaules, hanches, genoux
    he = [e[k] - h[k] for k in range(3)]                  # hanches -> épaules
    hg = [g[k] - h[k] for k in range(3)]                  # hanches -> genoux
    n = math.hypot(*he) * math.hypot(*hg) or 1
    cos = max(-1.0, min(1.0, sum(a * b for a, b in zip(he, hg)) / n))
    return 180 - math.degrees(math.acos(cos))             # debout droit = 0


def mesurer(points, px, monde, de_face):
    """Angles du côté le mieux vu. De face (mode choisi par la touche f), tronc et cou sont pris au MILIEU du corps."""
    vis_g = points[11].visibility + points[13].visibility + points[23].visibility
    vis_d = points[12].visibility + points[14].visibility + points[24].visibility
    i = 0 if vis_g >= vis_d else 1                        # 0 = gauche, 1 = droite
    e, c, p = px[EPAULE[i]], px[COUDE[i]], px[POIGNET[i]]
    h, o = px[HANCHE[i]], px[OREILLE[i]]

    if de_face:
        # L'oreille est À CÔTÉ de l'épaule, pas au-dessus : on prend le milieu du corps.
        e_m, h_m, o_m = milieu(px[11], px[12]), milieu(px[23], px[24]), milieu(px[7], px[8])
        tronc = max(inclinaison(e_m, h_m), penche_3d(monde))   # 2D + profondeur estimée
        cou = inclinaison(o_m, e_m)                             # tête inclinée sur le côté
    else:
        tronc = inclinaison(e, h)                         # dos penché vers l'avant
        cou = max(0.0, inclinaison(o, e) - tronc)         # tête penchée en plus du tronc

    return {
        "cote": "face" if de_face else ("gauche" if i == 0 else "droit"),
        "bras": angle(h, e, c),                           # bras levé par rapport au tronc
        "avant-bras": 180 - angle(e, c, p),               # 0 = bras tendu
        "tronc": tronc,
        "cou": cou,
        # Fiabilité séparée : tronc/cou d'un côté, bras de l'autre.
        "fiable_tronc": all(points[k[i]].visibility > VISIBLE for k in (EPAULE, HANCHE, OREILLE)),
        "fiable_bras": all(points[k[i]].visibility > VISIBLE for k in (COUDE, POIGNET)),
        # Liste des points mal vus (pour savoir POURQUOI ce n'est pas fiable).
        "manquants": [nom for nom, k in (("epaule", EPAULE), ("coude", COUDE), ("poignet", POIGNET),
                                         ("hanche", HANCHE), ("oreille", OREILLE))
                      if points[k[i]].visibility <= VISIBLE],
    }


def ecrire(frame, texte, y, couleur=(0, 255, 255)):
    cv2.putText(frame, texte, (10, y), cv2.FONT_HERSHEY_SIMPLEX, 0.8, couleur, 2)


# Le détecteur, en mode VIDEO : il suit le corps d'une image à l'autre (plus stable).
options = vision.PoseLandmarkerOptions(
    base_options=mt.BaseOptions(model_asset_path=MODELE),
    running_mode=vision.RunningMode.VIDEO,
    num_poses=1,                                   # un seul opérateur au poste
)
detecteur = vision.PoseLandmarker.create_from_options(options)
mesure = MesureTache()
# J8 - Grille RULA complète : la caméra mesure les ANGLES ; la charge et la répétition dépendent de la TÂCHE.
#   muscle = 1 : geste répété (> 4 fois / min) ou tenu ; force = 1 : charge de 2 à 10 kg (intermittente)
EFFORT_TACHE = {"T1": {"muscle": 1, "force": 0},     # prendre une pièce dans le bac bas : répétitif
                "T4": {"muscle": 1, "force": 1}}     # poser un carton (2 à 10 kg) en hauteur
base = store.ouvrir()                     # ouvre data/ergoshare.db (+ purge des mesures > 30 jours)
saisie = input("Pseudonyme de l'opérateur (Entrée = nouveau) : ").strip().upper()
if saisie and not re.fullmatch(r"OP-[0-9A-F]{4}", saisie):     # format imposé : OP + 4 caractères hexa
    print("Format refusé (attendu OP-XXXX, ex. OP-7F3A) : nouveau pseudonyme créé")
    saisie = ""
pseudo = saisie or store.nouveau_pseudo()
print("Opérateur :", pseudo)
client = connecter("vision")              # TLS + compte vision (mot de passe : variable ERGO_VISION_PASS)
dernier_envoi = 0.0                       # pour limiter ergo/pose à 5 messages par seconde

cap = cv2.VideoCapture(0, cv2.CAP_DSHOW)
cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))
cap.set(cv2.CAP_PROP_FRAME_WIDTH, 1280)
cap.set(cv2.CAP_PROP_FRAME_HEIGHT, 720)
cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)


def fermer():
    """Appelée À LA SORTIE, quoi qu'il arrive (q, erreur, Ctrl+C) : caméra, base et MQTT fermés proprement."""
    cap.release()
    cv2.destroyAllWindows()
    detecteur.close()
    base.close()
    client.loop_stop()
    client.disconnect()


atexit.register(fermer)
if not cap.isOpened():
    raise SystemExit("Caméra introuvable ou déjà utilisée (Teams, Zoom, navigateur...) : ferme l'autre application puis relance.")

print("Touches : 1 à 5 = démarrer la tâche T1 à T5 | s = arrêter la mesure | q = quitter")
dernier_bras = None        # dernières valeurs fiables du bras (bras, avant-bras)
neutre = {"bras": 0.0, "tronc": 0.0, "cou": 0.0}   # posture droite de référence (touche c)
alerte_jusqua = 0.0        # le message « redresse-toi » reste affiché jusqu'à cette heure
mode_face = False          # vue détectée automatiquement : False = profil, True = face
compteur_vue = 0           # nb d'images de suite qui contredisent la vue actuelle (anti-clignotement)
ref_face = None            # (tronc, cou) de TA posture droite, appris en arrivant de face
echantillons = []          # images servant à calculer ref_face
historique = deque(maxlen=8)   # 8 dernières mesures : on affiche leur MOYENNE (lisse le bruit image par image)
bruts = deque(maxlen=15)       # 15 dernières mesures brutes : la calibration (touche c) prend leur moyenne
ANGLES = ("bras", "avant-bras", "tronc", "cou")
cadence = deque(maxlen=30)     # J8 : heures des 30 dernières images -> images par seconde
while True:
    ok, frame = cap.read()                         # image en mémoire seulement
    t_image = time.time()                          # J8 : heure de l'image -> latence image -> RULA publié
    cadence.append(time.monotonic())
    if not ok:
        print("Caméra perdue (débranchée ou prise par une autre application) : arrêt.")
        break

    rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)   # OpenCV = BGR, MediaPipe = RGB
    image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
    resultat = detecteur.detect_for_video(image, int(time.monotonic() * 1000))

    if resultat.pose_landmarks:
        points = resultat.pose_landmarks[0]        # 33 points du corps
        h, w = frame.shape[:2]
        px = [(int(p.x * w), int(p.y * h)) for p in points]

        for c in vision.PoseLandmarksConnections.POSE_LANDMARKS:      # les os
            if points[c.start].visibility > VISIBLE and points[c.end].visibility > VISIBLE:
                cv2.line(frame, px[c.start], px[c.end], (255, 200, 0), 2)
        for p, (x, y) in zip(points, px):                             # les articulations
            couleur = (0, 200, 0) if p.visibility > VISIBLE else (0, 0, 255)
            cv2.circle(frame, (x, y), 4, couleur, -1)

        # Vue face / profil : on ne change que si 15 images DE SUITE le confirment clairement (pas de clignotement).
        vue = vue_de_face(points)
        compteur_vue = compteur_vue + 1 if (vue is not None and vue != mode_face) else 0
        if compteur_vue >= 15:
            mode_face, compteur_vue = not mode_face, 0
            historique.clear()                             # on ne mélange pas les mesures face et profil
            if mode_face:                                  # on arrive de face : on réapprend la posture droite
                ref_face, echantillons, alerte_jusqua = None, [], 0.0

        mesures = mesurer(points, px, resultat.pose_world_landmarks[0], mode_face)
        if not mode_face:
            bruts.append({k: mesures[k] for k in neutre})  # angles bruts, pour la calibration
            for k in neutre:
                mesures[k] = max(0.0, mesures[k] - neutre[k])  # profil : on retire le décalage de TA posture droite (touche c)
        if mesures["fiable_bras"]:
            dernier_bras = (mesures["bras"], mesures["avant-bras"])   # bras bien vu : on le mémorise
        elif dernier_bras:
            mesures["bras"], mesures["avant-bras"] = dernier_bras     # bras caché : on garde le dernier vu
        # Lissage : moyenne des 8 dernières images (≈ 0,25 s) pour que le score ne saute pas.
        historique.append({k: mesures[k] for k in ANGLES})
        for k in ANGLES:
            mesures[k] = sum(m[k] for m in historique) / len(historique)
        fiable = mesures["fiable_tronc"] and (mesures["fiable_bras"] or dernier_bras is not None)
        detail = score_rula(mesures, **EFFORT_TACHE.get(mesure.tache, {}))   # toutes les notes ; + effort de la tâche en cours
        score = detail["rula"]
        if time.monotonic() - dernier_envoi >= 0.2:      # 5 fois par seconde suffit au cobot
            dernier_envoi = time.monotonic()
            client.publish("ergo/pose", json.dumps({
                                "pseudo": pseudo, "ts": time.time(), "vue": "face" if mode_face else "profil",
                "t_image": round(t_image, 3),                    # J8 : pour mesurer la latence de bout en bout
                "fps": round((len(cadence) - 1) / max(cadence[-1] - cadence[0], 1e-6), 1),
                "fiable": bool(fiable),                          # False = squelette douteux → le cobot s'arrête
                "rula": None if mode_face else score,            # de face, pas de RULA
                # points 11 à 32 seulement : les points 0 à 10 sont le VISAGE, on ne les envoie jamais
                "points": [[round(p.x, 3), round(p.y, 3)] for p in points[11:]],
            }))
        if fiable and mesures["cote"] != "face":
            mesure.ajouter(score, {k: round(mesures[k], 1) for k in ANGLES})                 # de face, le penché n'est pas mesurable : on ne compte pas

        if mode_face:
            # DE FACE : pas de RULA, seulement « posture droite OK » ou « redresse-toi ».
            ecrire(frame, "VUE DE FACE", 30)
            y = 60
            if not mesures["fiable_tronc"]:
                ecrire(frame, "Recule : epaules et hanches doivent etre visibles", y, (255, 255, 255))
            elif ref_face is None:
                # 1re demi-seconde : on apprend TA posture droite (la caméra et le modèle ont un petit décalage).
                echantillons.append((mesures["tronc"], mesures["cou"]))
                if len(echantillons) >= 15:
                    ref_face = [sum(v) / len(v) for v in zip(*echantillons)]
                ecrire(frame, "Reste droit : prise de reference...", y, (255, 255, 255))
            else:
                # On compare à TA posture droite : plus de 15° d'écart = penché.
                if mesures["tronc"] - ref_face[0] > 15 or mesures["cou"] - ref_face[1] > 15:
                    alerte_jusqua = time.monotonic() + 1.0     # on garde l'alerte 1 s : plus de clignotement
                alerte = time.monotonic() < alerte_jusqua
                ecrire(frame, "POSTURE : redresse-toi" if alerte else "POSTURE DROITE : OK", y,
                       (0, 0, 255) if alerte else (0, 200, 0))
            ecrire(frame, "Pour mesurer une tache : se mettre de PROFIL", y + 30, (255, 255, 255))
        else:
            # DE PROFIL : angles + RULA, jamais de « redresse-toi ».
            ecrire(frame, f"cote {mesures['cote']}", 30)
            y = 60
            for nom in ("bras", "avant-bras", "tronc", "cou"):
                ecrire(frame, f"{nom}: {mesures[nom]:.0f}", y)
                y += 30
            ecrire(frame, f"RULA: {score}" + ("" if fiable else f" (peu fiable : {', '.join(mesures['manquants'])})"), y,
                   (0, 200, 0) if score <= 2 else (0, 165, 255) if score <= 4 else (0, 0, 255))
            ecrire(frame, f"notes : bras {detail['bras']}  av-bras {detail['avant-bras']}  "
                          f"cou {detail['cou']}  tronc {detail['tronc']}  (A={detail['A']} B={detail['B']})", y + 30)

    # État de la mesure, en bas de l'image
    etat = (f"MESURE {mesure.tache} : {len(mesure.scores)} images  (s = arreter)"
            if mesure.en_cours else
            "c = calibrer (debout droit, de profil)   1-5 = mesurer   q = quitter")
    ecrire(frame, etat, frame.shape[0] - 20, (255, 255, 255))

    cv2.imshow("ErgoShare - squelette (q pour quitter)", frame)
    touche = cv2.waitKey(1) & 0xFF
    if touche == ord("q"):
        if not mesure.en_cours:
            break
        print(f"Mesure {mesure.tache} en cours : s = l'enregistrer puis q, ou Q (Maj+q) = quitter SANS l'enregistrer")
    if touche == ord("Q"):
        break
    if ord("1") <= touche <= ord("5"):
        if mesure.en_cours:
            print(f"Mesure {mesure.tache} en cours : appuie d'abord sur s")
        else:
            mesure.demarrer(f"T{touche - ord('0')}")
            print("Mesure démarrée :", mesure.tache)
    elif touche == ord("s"):
        if not mesure.en_cours:
            print("Aucune mesure en cours : appuie d'abord sur 1 à 5 (pavé numérique ou Maj+1)")
        else:
            bilan = mesure.arreter()
            if bilan:
                store.enregistrer_bilan(base, pseudo, bilan)
                client.publish("ergo/rula", json.dumps({"pseudo": pseudo, "ts": time.time(), **bilan}), qos=1)
                print("Bilan enregistré :", bilan)
            else:
                print("Bilan : aucune image fiable")
    elif touche == ord("c") and bruts and not mode_face:
        neutre = {k: sum(b[k] for b in bruts) / len(bruts) for k in neutre}   # moyenne sur ~0,5 s
        print("Calibration : posture droite =", {k: round(v) for k, v in neutre.items()})
# Rien à fermer ici : fermer() s'en charge (enregistrée avec atexit).