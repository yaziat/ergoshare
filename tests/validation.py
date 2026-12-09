"""J8 - Tests de validation (conception §8) : mesure chaque indicateur et remplit docs/indicateurs.md.
  vision      latence image -> RULA publié < 0,5 s, et >= 15 images/s     (vision/pose_service.py lancé)
  plan        RULA moyen de l'homme en baisse d'au moins 1 point ; homme et cobot <= takt 60 s
  ordres      50 ordres légitimes du contrôleur : 0 refus ; cycle réel du cobot <= 60 s
              (contrôleur + Unity en Play, protection ON, cobot PAS en mode sûr)
  vie_privee  aucun fichier image dans data/, pseudonymes, aucune donnée de plus de 30 jours
  attaques    la console A1–A5 : 100 % bloquées (EN DERNIER : elle met le cobot en mode sûr)
Usage :  python -m tests.validation                    (tout, dans cet ordre)
         python -m tests.validation plan ordres        (au choix)
Mots de passe (jamais dans le code) : ERGO_HMI_PASS ; ERGO_CONTROLEUR_PASS en plus pour « attaques »."""
import json
import os
import queue
import re
import statistics
import subprocess
import sys
import time
from pathlib import Path

RACINE = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(RACINE))
from common.mqtt_securise import connecter

TAKT = 60
ATTAQUES = {"signature", "rejeu", "limites", "surete", "format", "mode_sur_refus"}
RAPPORT = RACINE / "docs" / "indicateurs.md"
BOITE = queue.Queue()
PLAN = {}                                         # dernier plan reçu (le broker le garde : il arrive dès l'abonnement)


def recu(c, u, m):
    BOITE.put((time.time(), m.topic, m.payload))
    if m.topic == "plan/affectation":
        try:
            PLAN["dernier"] = json.loads(m.payload)
        except ValueError:
            pass


def ecouter(topics):
    client = connecter("hmi", "validation")
    avant = client.on_connect

    def connecte(c, u, flags, rc, prop):
        avant(c, u, flags, rc, prop)
        c.subscribe([(t, 1) for t in topics])

    client.on_connect = connecte
    client.on_message = recu
    client.subscribe([(t, 1) for t in topics])
    return client


def messages(duree, arret=lambda: False):
    """Tous les messages reçus pendant `duree` secondes (ou jusqu'à ce que `arret()` soit vrai)."""
    fin = time.time() + duree
    while time.time() < fin and not arret():
        try:
            t, topic, brut = BOITE.get(timeout=0.2)
        except queue.Empty:
            continue
        try:
            yield t, topic, json.loads(brut)
        except ValueError:
            continue


# ---------- chaque test renvoie une liste de (indicateur, objectif, mesure, réussi ?) ----------

def test_vision():
    print("Vision : 20 s de mesure… (reste devant la caméra, de profil)")
    latences, fps = [], []
    for recu, topic, d in messages(20):
        if topic == "ergo/pose" and isinstance(d.get("t_image"), (int, float)):
            latences.append(recu - d["t_image"])
            if isinstance(d.get("fps"), (int, float)):
                fps.append(d["fps"])
    if not latences:
        return [("Latence image -> RULA (95 % des messages)", "< 0,5 s", "aucune posture reçue (vision lancée ?)", None),
                ("Images par seconde (vision)", ">= 15", "—", None)]
    latences.sort()
    p95 = latences[int(0.95 * (len(latences) - 1))]
    f = statistics.median(fps) if fps else 0
    return [("Latence image -> RULA (95 % des messages)", "< 0,5 s",
             f"{p95 * 1000:.0f} ms (médiane {statistics.median(latences) * 1000:.0f} ms, {len(latences)} messages)", p95 < 0.5),
            ("Images par seconde (vision)", ">= 15", f"{f:.1f} images/s", f >= 15)]


def test_plan():
    print("Plan : lecture du dernier plan publié…")
    fin = time.time() + 5
    while "dernier" not in PLAN and time.time() < fin:
        time.sleep(0.2)
    plan = PLAN.get("dernier")
    if not isinstance(plan, dict) or "affectation" not in plan:
        return [("Baisse du RULA moyen de l'homme", ">= 1 point", "aucun plan reçu", None)]
    av, ap = plan.get("rula_avant", 0), plan.get("rula_apres", 0)
    res = [("Baisse du RULA moyen de l'homme", ">= 1 point", f"{av:.2f} -> {ap:.2f} (-{av - ap:.2f})", av - ap >= 1)]
    if "charge_avant" in plan:
        ca, cp = plan["charge_avant"], plan["charge_apres"]
        res.append(("Charge de l'homme (RULA × durée)", "en baisse", f"{ca:.0f} -> {cp:.0f} (-{100 * (ca - cp) / ca:.0f} %)", cp < ca))
    res += [("Temps de l'homme par pièce (plan)", f"<= {TAKT} s", f"{plan.get('t_homme')} s", plan.get("t_homme", 999) <= TAKT),
            ("Temps du cobot par pièce (plan)", f"<= {TAKT} s", f"{plan.get('t_cobot')} s", plan.get("t_cobot", 999) <= TAKT)]
    return res


def test_ordres(n=50):
    print(f"Ordres légitimes : j'observe {n} ordres du contrôleur (≈ 2 à 3 min)…")
    ordres, refus, finis, premier, cycles = 0, [], 0, None, []
    debut_cycle = None
    for recu, topic, d in messages(8 * 60, arret=lambda: ordres >= n):
        if topic == "cobot/cmd":
            ordres += 1
            cle = (d.get("task"), d.get("action"), tuple(d.get("target") or ()))
            if premier is None:
                premier, debut_cycle = cle, recu
            elif cle == premier and recu - debut_cycle > 10:     # le cycle recommence
                cycles.append(recu - debut_cycle)
                debut_cycle = recu
        elif topic == "cobot/etat" and d.get("etat") == "fini":
            finis += 1
        elif topic == "securite/alerte" and d.get("type") in ATTAQUES:
            refus.append(f"{d.get('type')} : {d.get('detail')}")
    time.sleep(2)                                                 # la dernière alerte éventuelle
    for _, topic, d in messages(0.5):
        if topic == "securite/alerte" and d.get("type") in ATTAQUES:
            refus.append(f"{d.get('type')} : {d.get('detail')}")
    if ordres == 0:
        return [("Ordres légitimes refusés", "0", "aucun ordre vu (contrôleur lancé ?)", None)]
    res = [("Ordres légitimes refusés", f"0 sur {n}", f"{len(refus)} sur {ordres} ({finis} exécutés jusqu'au bout)"
            + (f" — {refus[0]}" if refus else ""), not refus and ordres >= n)]
    if cycles:
        pire = max(cycles)
        res.append(("Cycle réel du cobot (Unity)", f"<= {TAKT} s",
                    f"{statistics.mean(cycles):.0f} s en moyenne, {pire:.0f} s au pire ({len(cycles)} cycle(s))", pire <= TAKT))
    return res


def test_vie_privee():
    from attacks.console import a5
    return [(essai.replace("A5 ", "Vie privée : "), "aucun / conforme", preuve, ok) for essai, ok, preuve in a5(None)]


def test_attaques():
    if not os.environ.get("ERGO_CONTROLEUR_PASS"):
        return [("Attaques A1–A5 bloquées", "100 %", "ERGO_CONTROLEUR_PASS absent : non testé", None)]
    print("Attaques : console A1–A5…")
    sortie = subprocess.run([sys.executable, "-X", "utf8", "-m", "attacks.console"], cwd=RACINE,
                            capture_output=True, text=True, encoding="utf-8").stdout
    m = re.search(r"(\d+)/(\d+) attaques bloquées", sortie)
    if not m:
        return [("Attaques A1–A5 bloquées", "100 %", "résultat de la console illisible", None)]
    b, t = int(m.group(1)), int(m.group(2))
    return [("Attaques A1–A5 bloquées", "100 %", f"{b}/{t} essais bloqués ({100 * b // max(t, 1)} %)", b == t and t > 0)]


TESTS = {"vision": test_vision, "plan": test_plan, "ordres": test_ordres,
         "vie_privee": test_vie_privee, "attaques": test_attaques}


def main():
    choix = [a.lower() for a in sys.argv[1:]] or list(TESTS)
    inconnus = [a for a in choix if a not in TESTS]
    if inconnus:
        sys.exit(f"Tests inconnus : {inconnus} (au choix : {' '.join(TESTS)})")
    choix = [t for t in TESTS if t in choix]                      # attaques toujours en dernier
    client = None
    if any(t in choix for t in ("vision", "plan", "ordres")):
        client = ecouter(["ergo/pose", "plan/affectation", "cobot/cmd", "cobot/etat", "securite/alerte"])
        time.sleep(1)
    resultats = []
    for nom in choix:
        while not BOITE.empty():                                  # chaque test ne voit que SES messages
            BOITE.get()
        resultats += TESTS[nom]()
    if client:
        client.loop_stop()
        client.disconnect()

    quand = time.strftime("%Y-%m-%d %H:%M")
    nouvelles = {ind: f"| {ind} | {obj} | {mes} | {'✅' if ok else '❌' if ok is False else '⬜ non testé'} | {quand} |"
                 for ind, obj, mes, ok in resultats}
    print("\n" + "\n".join(nouvelles.values()))
    faits = [r for r in resultats if r[3] is not None]
    print(f"\n{sum(1 for r in faits if r[3])}/{len(faits)} indicateurs atteints")

    # Tests lancés un par un : on GARDE les lignes des autres indicateurs déjà mesurés
    anciennes = {}
    if RAPPORT.exists():
        for ligne in RAPPORT.read_text(encoding="utf-8").splitlines():
            if ligne.startswith("| ") and not ligne.startswith(("| Indicateur", "|---")):
                anciennes[ligne.split(" | ")[0][2:]] = ligne
    tableau = {**anciennes, **nouvelles}
    atteints = sum(1 for ligne in tableau.values() if "| ✅ |" in ligne)
    RAPPORT.parent.mkdir(exist_ok=True)
    RAPPORT.write_text("# ErgoShare — Tableau des indicateurs (J8)\n\n"
                       "| Indicateur | Objectif | Mesure | Résultat | Mesuré le |\n|---|---|---|---|---|\n"
                       + "\n".join(tableau.values()) + f"\n\n**{atteints}/{len(tableau)} indicateurs atteints**\n",
                       encoding="utf-8")
    print(f"Écrit dans {RAPPORT.relative_to(RACINE)}")
    if "attaques" in choix:
        print("Le cobot est sans doute en MODE SÛR : python -m hmi.interrupteur rearmer")


if __name__ == "__main__":
    main()
