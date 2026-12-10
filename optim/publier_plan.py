"""J6 - Outil de TEST : publie un plan choisi à la main sur plan/affectation (compte optim).
Sert à vérifier que l'ouvrier et le cobot de Unity changent de travail quand le plan change.
Usage :  python -m optim.publier_plan T2 T3 T4      (= tâches du COBOT ; les autres vont à l'homme)
Mot de passe : variable d'environnement ERGO_OPTIM_PASS (jamais dans le code)."""
import json
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter
from optim.optimiseur import TACHES_EXEMPLE, TAKT, PASSAGE, temps, rula_homme, charge_homme


def plan_force(cobot):
    taches = TACHES_EXEMPLE
    x = {t: int(t in cobot) for t in taches}
    t_homme, t_cobot = temps(taches, x)
    garde = [t for t in taches if not x[t]]
    return {
        "ts": time.time(), "mode": "normal", "taches_fatigue": [],
        "affectation": {t: "cobot" if x[t] else "homme" for t in taches},
        "rula_avant": rula_homme(taches, list(taches)), "rula_apres": rula_homme(taches, garde),
        "charge_avant": charge_homme(taches, list(taches)), "charge_apres": charge_homme(taches, garde),
        "t_homme": t_homme, "t_cobot": t_cobot, "passage": PASSAGE,
        "d_c": {t: taches[t]["d_c"] for t in taches},
    }


def main():
    cobot = [a.upper() for a in sys.argv[1:]]
    inconnues = [t for t in cobot if t not in TACHES_EXEMPLE]
    if inconnues:
        sys.exit(f"Tâches inconnues : {inconnues} (attendu : {list(TACHES_EXEMPLE)})")
    plan = plan_force(cobot)
    print("Plan :", plan["affectation"])
    for qui, t in (("homme", plan["t_homme"]), ("cobot", plan["t_cobot"])):
        print(f"  {qui} : {t} s " + ("(sous le takt)" if t <= TAKT else f"(DÉPASSE le takt de {TAKT} s)"))
    client = connecter("optim", "publier")
    info = client.publish("plan/affectation", json.dumps(plan), qos=1, retain=True)
    info.wait_for_publish(timeout=5)
    client.loop_stop()
    client.disconnect()
    print("Publié sur plan/affectation.")


if __name__ == "__main__":
    main()
