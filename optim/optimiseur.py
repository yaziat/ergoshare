"""J4 - Optimiseur : qui fait quoi, l'homme ou le cobot ?"""
import time
from pulp import LpProblem, LpMinimize, LpSolveStatus, lpSum, COIN_CMD

TAKT = 60  # secondes : temps max pour une pièce
SEUIL_RULA = 5  # RULA >= 5 : posture à risque, même si la tâche est courte
ECART_MAX = 20  # secondes : mode normal, l'écart de temps homme / cobot ne dépasse pas 20 s (équilibre)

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


def temps(taches, affectation):
    t_homme = sum(taches[t]["d_h"] for t in taches if affectation[t] == 0)
    t_cobot = sum(taches[t]["d_c"] for t in taches if affectation[t] == 1)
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
    }


if __name__ == "__main__":
    avant = sum(t["d_h"] for t in TACHES_EXEMPLE.values())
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