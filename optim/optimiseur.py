"""J4 - Optimiseur : qui fait quoi, l'homme ou le cobot ?"""
import time
from pulp import LpProblem, LpMinimize, LpSolveStatus, lpSum, COIN_CMD

TAKT = 60  # secondes : temps max pour une pièce
SEUIL_RULA = 5  # RULA >= 5 : posture à risque, même si la tâche est courte
ECART_MAX = 20  # secondes : mode normal, l'écart de temps homme / cobot ne dépasse pas 20 s (équilibre)
# J6 - Travail EN DÉCALÉ : la pièce passe de l'un à l'autre par un tampon. Chaque passage (poser au tampon,
# reprendre au tampon, poser en sortie) coûte PASSAGE secondes à celui qui le fait :
#   amont (il a T1) : 1 passage (vers le tampon, ou vers sa sortie) ; aval avec des tâches sur la pièce : 2 passages.
PASSAGE = 4
TACHES_PIECE = ("T1", "T2", "T3", "T5")   # T4 (le carton) ne touche pas la pièce

# Exemple du cahier des charges : 68 s pour l'homme seul (takt 60 s).
# Les "rula" ici sont des valeurs d'exemple : les vraies mesures (ergo/rula) les remplacent.
# Le cobot sait faire les 5 tâches (choix de Yazid, J6 : T3 et T5 mesurées parmi les plus pénibles) ;
# la règle 2 (takt du cobot) l'empêche quand même de tout prendre (86 s > 60 s).
TACHES_EXEMPLE = {
    "T1": {"nom": "Prendre la pièce (bac bas)", "d_h": 16, "d_c": 18, "rula": 5, "faisable": 1},
    "T2": {"nom": "Visser 4 vis",               "d_h": 14, "d_c": 30, "rula": 3, "faisable": 1},
    "T3": {"nom": "Contrôle visuel",            "d_h": 10, "d_c": 10, "rula": 2, "faisable": 1},
    "T4": {"nom": "Poser le carton en hauteur", "d_h": 18, "d_c": 16, "rula": 6, "faisable": 1},
    "T5": {"nom": "Étiqueter",                  "d_h": 10, "d_c": 12, "rula": 2, "faisable": 1},
}


def optimiser(taches, takt=TAKT, seuil=SEUIL_RULA, ecart=ECART_MAX, forcer=()):
    """taches = {id: {"d_h", "d_c", "rula", "faisable"}} -> {id: 0 ou 1}
    ecart=None : pas de règle d'équilibre (mode fatigue : le cobot peut prendre la majorité du travail).
    forcer : tâches où la posture se dégrade (fatigue) -> données au cobot."""
    prob = LpProblem("ErgoShare", LpMinimize)
    # x[t] = 1 si le cobot prend la tâche, 0 si l'homme la garde
    x = {t: prob.add_variable(f"x_{t}", cat="Binary") for t in taches}

    # But : le moins de pénibilité possible pour l'homme
    prob += lpSum((1 - x[t]) * taches[t]["rula"] * taches[t]["d_h"] for t in taches)
    t_homme = lpSum((1 - x[t]) * taches[t]["d_h"] for t in taches)
    t_cobot = lpSum(x[t] * taches[t]["d_c"] for t in taches)
    # Passages de la pièce (décalé) : z = l'homme est en aval avec des tâches pièce, w = le cobot l'est
    if "T1" in taches:
        x1 = x["T1"]
        z = prob.add_variable("z_homme_aval", cat="Binary")
        w = prob.add_variable("w_cobot_aval", cat="Binary")
        for t in TACHES_PIECE[1:]:
            if t in taches:
                prob += z >= x1 - x[t]          # T1 au cobot et t à l'homme -> l'homme reprend au tampon
                prob += w >= x[t] - x1          # T1 à l'homme et t au cobot -> le cobot reprend au tampon
        t_homme = t_homme + PASSAGE * ((1 - x1) + 2 * z)
        t_cobot = t_cobot + PASSAGE * (x1 + 2 * w)
    # Règle 1 : l'homme finit avant le takt
    prob += t_homme <= takt
    # Règle 2 : le cobot finit avant le takt
    prob += t_cobot <= takt
    # Règle 3 : le cobot ne prend pas une tâche qu'il ne sait pas faire
    for t in taches:
        if not taches[t]["faisable"]:
            prob += x[t] == 0
    # Règle 4 : une tâche à risque (RULA >= seuil) va au cobot s'il sait la faire, même si elle est courte
    if seuil is not None:
        for t in taches:
            if taches[t]["faisable"] and taches[t]["rula"] >= seuil:
                prob += x[t] == 1
    # Règle 6 (mode fatigue) : une tâche où la posture se dégrade va au cobot (il sait toutes les faire)
    for t in forcer:
        if t in taches and taches[t]["faisable"]:
            prob += x[t] == 1
    # Règle 5 (mode normal) : équilibre, l'écart de temps entre l'homme et le cobot reste sous la limite
    if ecart is not None:
        prob += t_homme - t_cobot <= ecart
        prob += t_cobot - t_homme <= ecart

    resultat = prob.solve(COIN_CMD(msg=0))
    if resultat.status != LpSolveStatus.Optimal:
        # Impossible sous le takt : on lâche les règles une par une, de la moins importante à la plus importante
        if ecart is not None:                                   # 1) l'équilibre (règle 5)
            return optimiser(taches, takt, seuil, None, forcer)
        if forcer:                                              # 2) les tâches fatiguées (règle 6)
            return optimiser(taches, takt, seuil, None, ())
        if seuil is not None:                                   # 3) les tâches à risque (règle 4)
            return optimiser(taches, takt, None, None, ())      # -> il reste les règles 1 à 3
        raise ValueError("Aucune répartition possible sous le takt")
    return {t: round(x[t].value()) for t in taches}


def passages(affectation):
    """Nombre de passages de pièce (homme, cobot) en décalé. affectation = {t: 1 cobot / 0 homme}."""
    if "T1" not in affectation:
        return 0, 0
    amont = affectation["T1"]                                       # 1 = cobot, 0 = homme
    aval_a_des_taches = any(affectation[t] != amont for t in TACHES_PIECE[1:] if t in affectation)
    p_amont, p_aval = 1, (2 if aval_a_des_taches else 0)
    return (p_aval, p_amont) if amont else (p_amont, p_aval)


def temps(taches, affectation):
    """Temps de cycle de l'homme et du cobot : leurs tâches + leurs passages de pièce."""
    p_h, p_c = passages(affectation)
    t_homme = sum(taches[t]["d_h"] for t in taches if affectation[t] == 0) + PASSAGE * p_h
    t_cobot = sum(taches[t]["d_c"] for t in taches if affectation[t] == 1) + PASSAGE * p_c
    return t_homme, t_cobot


def rula_homme(taches, garde):
    """RULA moyen du travail de l'homme, pondéré par la durée de chaque tâche."""
    duree = sum(taches[t]["d_h"] for t in garde)
    return round(sum(taches[t]["rula"] * taches[t]["d_h"] for t in garde) / duree, 2) if duree else 0


def charge_homme(taches, garde):
    """Pénibilité totale de l'homme = somme RULA × durée de ses tâches (c'est ce que l'optimiseur minimise).
    Plus parlant que la moyenne : la moyenne peut monter alors que l'homme a beaucoup moins de travail pénible."""
    return round(sum(taches[t]["rula"] * taches[t]["d_h"] for t in garde), 1)


def baisse(avant, apres):
    """Baisse en % (ex. 246.6 -> 60.1 = 76 %)."""
    return round(100 * (avant - apres) / avant) if avant else 0


def faire_plan(taches, takt=TAKT, fatigue=()):
    """Calcule le plan complet, prêt à publier sur plan/affectation.
    fatigue = tâches où la posture se dégrade : mode fatigue, plus de règle d'équilibre,
    et ces tâches vont au cobot (si ça reste sous le takt)."""
    x = optimiser(taches, takt, ecart=None if fatigue else ECART_MAX, forcer=fatigue)
    t_homme, t_cobot = temps(taches, x)
    return {
        "ts": time.time(),
        "mode": "fatigue" if fatigue else "normal",
        "taches_fatigue": sorted(fatigue),
        "affectation": {t: "cobot" if x[t] else "homme" for t in taches},
        "rula_avant": rula_homme(taches, list(taches)),
        "rula_apres": rula_homme(taches, [t for t in taches if x[t] == 0]),
        "charge_avant": charge_homme(taches, list(taches)),
        "charge_apres": charge_homme(taches, [t for t in taches if x[t] == 0]),
        "t_homme": t_homme,
        "t_cobot": t_cobot,
        "passage": PASSAGE,
        "d_c": {t: taches[t]["d_c"] for t in taches},   # le contrôleur minute chaque tâche du cobot sur sa durée
    }


if __name__ == "__main__":
    avant = temps(TACHES_EXEMPLE, {t: 0 for t in TACHES_EXEMPLE})[0]   # l'homme seul (passage en sortie compris)
    print(f"Avant : homme seul = {avant} s (takt {TAKT} s)")

    debut = time.perf_counter()
    plan = faire_plan(TACHES_EXEMPLE)
    duree = time.perf_counter() - debut

    for t, qui in plan["affectation"].items():
        print(f"  {t} {TACHES_EXEMPLE[t]['nom']:<28} -> {qui}")
    print(f"Après : homme = {plan['t_homme']} s, cobot = {plan['t_cobot']} s, calcul en {duree:.2f} s")
    print(f"Charge de l'homme (RULA × durée) : {plan['charge_avant']} -> {plan['charge_apres']} "
          f"(-{baisse(plan['charge_avant'], plan['charge_apres'])} %)")
    assert plan["t_homme"] <= TAKT and plan["t_cobot"] <= TAKT and duree < 2
    print("OK : homme et cobot sous le takt, calcul < 2 s")