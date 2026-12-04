import time
import cv2

LARGEUR, HAUTEUR, FPS = 1280, 720, 30      # HD : assez de détails, encore fluide
SEUIL_NET = 100                            # en dessous : image floue

def ouvrir_camera(index=0):
    cap = cv2.VideoCapture(index, cv2.CAP_DSHOW)                    # pilote Windows : prend mieux les réglages
    cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))  # format compressé : HD rapide en USB
    cap.set(cv2.CAP_PROP_FRAME_WIDTH, LARGEUR)
    cap.set(cv2.CAP_PROP_FRAME_HEIGHT, HAUTEUR)
    cap.set(cv2.CAP_PROP_FPS, FPS)
    cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)     # toujours l'image la plus récente (pas de retard)
    cap.set(cv2.CAP_PROP_AUTOFOCUS, 1)      # mise au point automatique, si la webcam la propose
    return cap

def nettete(image):
    """Variance du Laplacien : beaucoup de contours nets = valeur haute."""
    gris = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
    return cv2.Laplacian(gris, cv2.CV_64F).var()

cap = ouvrir_camera()
if not cap.isOpened():
    raise SystemExit("Webcam introuvable")

# La webcam peut refuser un réglage : on affiche ce qu'elle donne vraiment.
print("Résolution obtenue :", int(cap.get(cv2.CAP_PROP_FRAME_WIDTH)), "x",
      int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT)), "à", cap.get(cv2.CAP_PROP_FPS), "i/s")

avant, fps = time.time(), 0.0
while True:
    ok, frame = cap.read()                  # image en MÉMOIRE seulement (vie privée)
    if not ok:
        break

    maintenant = time.time()
    fps = 0.9 * fps + 0.1 * (1 / max(maintenant - avant, 1e-6))   # moyenne lissée
    avant = maintenant

    net = nettete(frame)
    couleur = (0, 200, 0) if net >= SEUIL_NET else (0, 0, 255)    # vert = net, rouge = flou
    cv2.putText(frame, f"{fps:4.1f} i/s  nettete {net:5.0f}", (10, 30),
                cv2.FONT_HERSHEY_SIMPLEX, 0.8, couleur, 2)

    cv2.imshow("ErgoShare - camera (q pour quitter)", frame)
    if cv2.waitKey(1) & 0xFF == ord("q"):
        break

cap.release()
cv2.destroyAllWindows()