"""Score RULA (1 à 7) à partir des angles mesurés par la caméra (« RULA approché »)."""

# Table A : [bras 1-6][avant-bras 1-3][(poignet 1-4, rotation 1-2) → colonne 0-7]
TABLE_A = [
    [[1, 2, 2, 2, 2, 3, 3, 3], [2, 2, 2, 2, 3, 3, 3, 3], [2, 3, 3, 3, 3, 3, 4, 4]],
    [[2, 3, 3, 3, 3, 4, 4, 4], [3, 3, 3, 3, 3, 4, 4, 4], [3, 4, 4, 4, 4, 4, 5, 5]],
    [[3, 3, 4, 4, 4, 4, 5, 5], [3, 4, 4, 4, 4, 4, 5, 5], [4, 4, 4, 4, 4, 5, 5, 5]],
    [[4, 4, 4, 4, 4, 5, 5, 5], [4, 4, 4, 4, 4, 5, 5, 5], [4, 4, 4, 5, 5, 5, 6, 6]],
    [[5, 5, 5, 5, 5, 6, 6, 7], [5, 6, 6, 6, 6, 7, 7, 7], [6, 6, 6, 7, 7, 7, 7, 8]],
    [[7, 7, 7, 7, 7, 8, 8, 9], [8, 8, 8, 8, 8, 9, 9, 9], [9, 9, 9, 9, 9, 9, 9, 9]],
]

# Table B : [cou 1-6][(tronc 1-6, jambes 1-2) → colonne 0-11]
TABLE_B = [
    [1, 3, 2, 3, 3, 4, 5, 5, 6, 6, 7, 7],
    [2, 3, 2, 3, 4, 5, 5, 5, 6, 7, 7, 7],
    [3, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 7],
    [5, 5, 5, 6, 6, 7, 7, 7, 7, 7, 8, 8],
    [7, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 8],
    [8, 8, 8, 8, 8, 8, 8, 9, 9, 9, 9, 9],
]

# Table C : [score C 1-8+][score D 1-7+] → score final 1-7
TABLE_C = [
    [1, 2, 3, 3, 4, 5, 5],
    [2, 2, 3, 4, 4, 5, 5],
    [3, 3, 3, 4, 4, 5, 6],
    [3, 3, 3, 4, 5, 6, 6],
    [4, 4, 4, 5, 6, 7, 7],
    [4, 4, 5, 6, 6, 7, 7],
    [5, 5, 6, 6, 7, 7, 7],
    [5, 5, 6, 7, 7, 7, 7],
]


def note_bras(flexion):
    """Bras levé devant (0 = le long du corps)."""
    if flexion <= 20:
        return 1
    if flexion <= 45:
        return 2
    if flexion <= 90:
        return 3
    return 4


def note_avant_bras(flexion):
    """Avant-bras : zone confortable entre 60 et 100° de flexion."""
    return 1 if 60 <= flexion <= 100 else 2


def note_cou(flexion):
    if flexion <= 10:
        return 1
    if flexion <= 20:
        return 2
    return 3


def note_tronc(flexion):
    if flexion <= 5:          # bien droit (tolérance de mesure)
        return 1
    if flexion <= 20:
        return 2
    if flexion <= 60:
        return 3
    return 4


def score_rula(mesures, poignet=2, rotation=1, jambes=1, muscle=0, force=0):
    """mesures = dict avec 'bras', 'avant-bras', 'tronc', 'cou' (en degrés).
    poignet / rotation / jambes : non mesurés par la caméra -> valeurs par défaut.
    muscle (0 ou 1) et force (0 à 3) : dépendent de la tâche."""
    bras = note_bras(mesures["bras"])
    avant_bras = note_avant_bras(mesures["avant-bras"])
    cou = note_cou(mesures["cou"])
    tronc = note_tronc(mesures["tronc"])

    a = TABLE_A[bras - 1][avant_bras - 1][(poignet - 1) * 2 + (rotation - 1)]
    b = TABLE_B[cou - 1][(tronc - 1) * 2 + (jambes - 1)]
    c = min(a + muscle + force, 8)        # score « bras + poignet »
    d = min(b + muscle + force, 7)        # score « cou + tronc + jambes »
    return {
        "bras": bras, "avant-bras": avant_bras, "cou": cou, "tronc": tronc,
        "A": a, "B": b, "C": c, "D": d,
        "rula": TABLE_C[c - 1][d - 1],
    }


if __name__ == "__main__":
    # Tes 5 postures de J2
    postures = {
        "debout droit": {"bras": 6, "avant-bras": 10, "tronc": 6, "cou": 0},
        "bras devant": {"bras": 95, "avant-bras": 10, "tronc": 6, "cou": 0},
        "bras en haut": {"bras": 150, "avant-bras": 10, "tronc": 6, "cou": 0},
        "penché 45°": {"bras": 40, "avant-bras": 35, "tronc": 47, "cou": 17},
        "tête baissée": {"bras": 6, "avant-bras": 10, "tronc": 6, "cou": 50},
    }
    for nom, m in postures.items():
        s = score_rula(m)
        print(f"{nom:14s} -> RULA {s['rula']}  (C={s['C']}, D={s['D']})")