import time
from pathlib import Path
import cv2
import mediapipe as mp
from mediapipe.tasks import python as mt
from mediapipe.tasks.python import vision
from angles import angle, inclinaison

MODELE = str(Path(__file__).parent / "models" / "pose_landmarker_full.task")   # à côté du script
VISIBLE = 0.6                      # sous ce score, un point n'est pas fiable

# Numéros MediaPipe des points utiles : (gauche, droite)
EPAULE, COUDE, POIGNET, HANCHE, OREILLE = (11, 12), (13, 14), (15, 16), (23, 24), (7, 8)


def mesurer(points, px):
    """Angles du côté le mieux vu (de profil, un côté est caché)."""
    vis_g = points[11].visibility + points[13].visibility + points[23].visibility
    vis_d = points[12].visibility + points[14].visibility + points[24].visibility
    i = 0 if vis_g >= vis_d else 1                        # 0 = gauche, 1 = droite
    e, c, p = px[EPAULE[i]], px[COUDE[i]], px[POIGNET[i]]
    h, o = px[HANCHE[i]], px[OREILLE[i]]

    tronc = inclinaison(e, h)                             # dos penché vers l'avant
    return {
        "cote": "gauche" if i == 0 else "droit",
        "bras": angle(h, e, c),                           # bras levé par rapport au tronc
        "avant-bras": 180 - angle(e, c, p),               # 0 = bras tendu
        "tronc": tronc,
        "cou": max(0.0, inclinaison(o, e) - tronc),       # tête penchée en plus du tronc
    }


# Le détecteur, en mode VIDEO : il suit le corps d'une image à l'autre (plus stable).
options = vision.PoseLandmarkerOptions(
    base_options=mt.BaseOptions(model_asset_path=MODELE),
    running_mode=vision.RunningMode.VIDEO,
    num_poses=1,                                   # un seul opérateur au poste
)
detecteur = vision.PoseLandmarker.create_from_options(options)

cap = cv2.VideoCapture(0, cv2.CAP_DSHOW)
cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))
cap.set(cv2.CAP_PROP_FRAME_WIDTH, 1280)
cap.set(cv2.CAP_PROP_FRAME_HEIGHT, 720)
cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)

while True:
    ok, frame = cap.read()                         # image en mémoire seulement
    if not ok:
        break

    rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)   # OpenCV = BGR, MediaPipe = RGB
    image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
    resultat = detecteur.detect_for_video(image, int(time.monotonic() * 1000))

    if resultat.pose_landmarks:
        points = resultat.pose_landmarks[0]        # 33 points du corps
        h, w = frame.shape[:2]
        # x, y sont entre 0 et 1 : on les convertit en pixels.
        px = [(int(p.x * w), int(p.y * h)) for p in points]

        for c in vision.PoseLandmarksConnections.POSE_LANDMARKS:      # les os
            if points[c.start].visibility > VISIBLE and points[c.end].visibility > VISIBLE:
                cv2.line(frame, px[c.start], px[c.end], (255, 200, 0), 2)
        for p, (x, y) in zip(points, px):                             # les articulations
            couleur = (0, 200, 0) if p.visibility > VISIBLE else (0, 0, 255)
            cv2.circle(frame, (x, y), 4, couleur, -1)

        mesures = mesurer(points, px)                                 # les angles
        y = 30
        for nom, valeur in mesures.items():
            texte = f"{nom}: {valeur:.0f}" if isinstance(valeur, float) else f"cote {valeur}"
            cv2.putText(frame, texte, (10, y), cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 255, 255), 2)
            y += 30

    cv2.imshow("ErgoShare - squelette (q pour quitter)", frame)
    if cv2.waitKey(1) & 0xFF == ord("q"):
        break

cap.release()
cv2.destroyAllWindows()
detecteur.close()