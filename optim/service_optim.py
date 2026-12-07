"""J4 - Service optimiseur : écoute ergo/rula, recalcule le plan, publie plan/affectation."""
import json
import queue
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter
from db import store
from optim.optimiseur import TACHES_EXEMPLE, baisse, faire_plan

HAUSSE_FATIGUE = 1.0   # RULA d'une tâche >= sa meilleure valeur + 1 point : la posture se dégrade = fatigue


def lire_bilan(payload, taches):
    """Ne jamais croire un message, même s'il vient du broker : on vérifie tout."""
    try:
        bilan = json.loads(payload)
        tache, rula = bilan["tache"], float(bilan["rula_moyen"])
    except (ValueError, KeyError, TypeError):
        return None                                   # pas du JSON, champ manquant…
    if tache not in taches or not 1 <= rula <= 7:      # tâche inconnue ou RULA hors 1–7
        return None
    return tache, rula


def main():
    base = store.ouvrir()
    if not store.lire_taches(base):                   # première fois : on remplit la table tache
        store.ecrire_taches(base, TACHES_EXEMPLE)
        print("Table tache remplie avec l'exemple (5 tâches)")
    taches = store.lire_taches(base)

    # RULA : valeurs d'exemple, remplacées par les vraies mesures déjà en base
    rula = {t: v["rula"] for t, v in TACHES_EXEMPLE.items() if t in taches}
    rula.update({t: r for t, r in store.dernier_rula(base).items() if t in taches})
    meilleur = dict(rula)        # meilleure posture connue de chaque tâche (RULA le plus bas)
    degradee = {}                # tâche -> True si sa posture s'est dégradée (fatigue)

    boite = queue.Queue()                             # le fil MQTT dépose, la boucle principale traite
    client = connecter("optim")
    client.on_message = lambda c, u, msg: boite.put(msg.payload)
    client.subscribe("ergo/rula", qos=1)

    def publier(raison):
        fatigue = [t for t, d in degradee.items() if d]   # tâches où la posture se dégrade
        plan = faire_plan({t: {**v, "rula": rula.get(t, 1)} for t, v in taches.items()}, fatigue=fatigue)
        store.enregistrer_plan(base, plan)
        client.publish("plan/affectation", json.dumps(plan), qos=1, retain=True)   # le broker garde le dernier plan pour les retardataires
        cobot = [t for t, qui in plan["affectation"].items() if qui == "cobot"]
        mode = f"fatigue {fatigue}" if fatigue else "normal"
        print(f"[{raison}] mode {mode} | cobot = {cobot} | homme {plan['t_homme']} s, cobot {plan['t_cobot']} s | "
              f"charge homme {plan['charge_avant']} -> {plan['charge_apres']} (-{baisse(plan['charge_avant'], plan['charge_apres'])} %)")

    publier("démarrage")
    print("En attente des bilans sur ergo/rula… (Ctrl+C pour quitter)")
    try:
        while True:
            try:
                payload = boite.get(timeout=1)        # timeout : Ctrl+C reste possible sous Windows
            except queue.Empty:
                continue
            lu = lire_bilan(payload, taches)
            if lu is None:
                print("Message refusé : format invalide")
                continue
            tache, valeur = lu
            rula[tache] = valeur
            degradee[tache] = valeur >= meilleur.get(tache, valeur) + HAUSSE_FATIGUE
            meilleur[tache] = min(meilleur.get(tache, valeur), valeur)
            if degradee[tache]:
                print(f"Fatigue : la posture de {tache} se dégrade ({valeur}, meilleure {meilleur[tache]})")
            publier(f"nouveau RULA {tache} = {valeur}")
    except KeyboardInterrupt:
        pass
    finally:
        client.loop_stop()
        client.disconnect()
        base.close()


if __name__ == "__main__":
    main()