import math

def angle(a, b, c):
    """Angle en b (en degrés) entre les segments b->a et b->c. a, b, c = (x, y)."""
    bax, bay = a[0] - b[0], a[1] - b[1]
    bcx, bcy = c[0] - b[0], c[1] - b[1]
    produit = bax * bcx + bay * bcy                      # produit scalaire
    normes = math.hypot(bax, bay) * math.hypot(bcx, bcy) # longueurs des 2 segments
    if normes == 0:
        return 0.0
    cos = max(-1.0, min(1.0, produit / normes))          # sécurité : rester dans [-1, 1]
    return math.degrees(math.acos(cos))

def inclinaison(haut, bas):
    """Angle (en degrés) entre le segment bas->haut et la verticale. 0 = bien droit."""
    dx, dy = haut[0] - bas[0], bas[1] - haut[1]          # y de l'image va vers le BAS
    return abs(math.degrees(math.atan2(dx, dy)))