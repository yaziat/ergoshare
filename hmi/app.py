"""J8 - IHM du superviseur (Streamlit) : posture en direct, RULA, plan homme / cobot (Gantt), cobot, alertes,
interrupteur de protection et réarmement.
Compte HMI (ACL) : il LIT tout, il n'ÉCRIT que sur hmi/commande. Aucune image : seulement le squelette (sans visage).
Lancer, depuis ergoshare :
    $env:ERGO_HMI_PASS = Read-Host "mdp hmi"
    .\\.venv\\Scripts\\streamlit run hmi/app.py
"""
import json
import sqlite3
import sys
import threading
import time
from collections import deque
from pathlib import Path

import plotly.graph_objects as go
import streamlit as st

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from common.mqtt_securise import connecter
from db import store
from optim.gantt import figure_gantt
from optim.optimiseur import TACHES_EXEMPLE, baisse

TOPICS = ["ergo/pose", "ergo/rula", "plan/affectation", "cobot/cmd", "cobot/etat", "securite/alerte"]
ATTAQUES = {"signature", "rejeu", "limites", "surete", "format"}
# Squelette MediaPipe (numéros d'origine) ; on reçoit les points 11 à 32 : le visage (0 à 10) n'est jamais envoyé
OS = [(11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (11, 23), (12, 24), (23, 24),
      (23, 25), (25, 27), (24, 26), (26, 28)]


class Etat:
    """Ce que l'IHM sait du système. Rempli par le fil MQTT, lu par la page (d'où le verrou)."""

    def __init__(self):
        self.verrou = threading.Lock()
        self.pose = None                  # dernier message ergo/pose
        self.latences = deque(maxlen=50)  # ts du message -> réception (s)
        self.bilans = deque(maxlen=20)    # derniers ergo/rula
        self.plan = None                  # dernier plan/affectation
        self.ordre = None                 # dernier ordre vu sur cobot/cmd
        self.cobot = None                 # dernier cobot/etat
        self.alertes = deque(maxlen=50)   # (heure, type, détail)
        self.protection = None            # None = pas encore de nouvelle (ON par défaut dans Unity)
        self.mode_sur = False

    def recevoir(self, client, userdata, m):
        try:
            d = json.loads(m.payload)
        except ValueError:
            return                        # ne jamais croire un message : pas du JSON -> ignoré
        if not isinstance(d, dict):
            return
        maintenant = time.time()
        with self.verrou:
            if m.topic == "ergo/pose":
                self.pose = d
                depart = d.get("t_image", d.get("ts"))     # heure de l'IMAGE : latence de bout en bout
                if isinstance(depart, (int, float)):
                    self.latences.append(maintenant - depart)
            elif m.topic == "ergo/rula":
                self.bilans.append(d)
            elif m.topic == "plan/affectation" and isinstance(d.get("affectation"), dict):
                self.plan = d
            elif m.topic == "cobot/cmd":
                self.ordre = d
            elif m.topic == "cobot/etat":
                self.cobot = d
            elif m.topic == "securite/alerte":
                type_, detail = str(d.get("type", "?"))[:30], str(d.get("detail", ""))[:300]
                self.alertes.appendleft((time.strftime("%H:%M:%S"), type_, detail))
                if type_ == "protection":
                    self.protection = "RÉACTIVÉE" in detail
                elif type_ == "mode_sur":
                    self.mode_sur = True
                elif type_ == "rearmement":
                    self.mode_sur = False


@st.cache_resource
def demarrer():
    """Une seule connexion MQTT pour toute la vie de l'IHM (Streamlit relance la page à chaque clic)."""
    etat = Etat()
    client = connecter("hmi", "app")
    avant = client.on_connect

    def connecte(c, u, flags, rc, prop):
        avant(c, u, flags, rc, prop)
        c.subscribe([(t, 1) for t in TOPICS])          # (re)abonnement à chaque (re)connexion

    client.on_connect = connecte
    client.on_message = etat.recevoir
    client.subscribe([(t, 1) for t in TOPICS])
    return etat, client


def commande(client, **contenu):
    client.publish("hmi/commande", json.dumps({**contenu, "ts": time.time()}), qos=1)


def base_lecture():
    """La base en LECTURE SEULE : l'IHM ne modifie jamais les mesures."""
    if not store.BASE.exists():
        return None
    return sqlite3.connect(f"file:{store.BASE.as_posix()}?mode=ro", uri=True)


def figure_squelette(points):
    fig = go.Figure()
    for a, b in OS:
        pa, pb = points[a - 11], points[b - 11]
        fig.add_trace(go.Scatter(x=[pa[0], pb[0]], y=[pa[1], pb[1]], mode="lines+markers",
                                 line={"width": 5, "color": "#1565c0"}, marker={"size": 8}, showlegend=False))
    fig.update_layout(height=330, margin={"l": 10, "r": 10, "t": 10, "b": 10},
                      xaxis={"range": [0, 1], "visible": False},
                      yaxis={"range": [1, 0], "visible": False, "scaleanchor": "x"})
    return fig


# ---------------------------------------------------------------- la page
st.set_page_config(page_title="ErgoShare · IHM superviseur", layout="wide")
st.title("ErgoShare · IHM superviseur")

try:
    etat, client = demarrer()
except SystemExit as e:                                 # mot de passe absent
    st.error(f"{e}  →  dans le terminal : $env:ERGO_HMI_PASS = Read-Host \"mdp hmi\", puis relance.")
    st.stop()

with st.sidebar:
    st.header("Commandes du superviseur")
    st.caption("Seul le compte HMI peut écrire sur hmi/commande (ACL). Le cobot confirme par une alerte.")
    if st.button("🟢 Protection ON", width="stretch"):
        commande(client, commande="protection", valeur=True)
    if st.button("🔴 Protection OFF (démo)", width="stretch"):
        commande(client, commande="protection", valeur=False)
    if st.button("🔁 Réarmer le cobot", width="stretch", type="primary"):
        commande(client, commande="rearmer")
    st.divider()
    st.caption("Vie privée : aucune image, pas de visage, opérateurs sous pseudonyme OP-XXXX.")


@st.fragment(run_every=1)
def direct():
    """Ce qui change vite : posture, cobot, alertes (rafraîchi chaque seconde)."""
    with etat.verrou:
        pose, ordre, cobot = etat.pose, etat.ordre, etat.cobot
        latences, alertes = list(etat.latences), list(etat.alertes)
        protection, mode_sur = etat.protection, etat.mode_sur

    c1, c2, c3, c4 = st.columns(4)
    if mode_sur:
        c1.error("🚨 ATTAQUE : MODE SÛR — réarmement requis")
    elif protection is False:
        c1.error("🔴 PROTECTION OFF")
    else:
        c1.success("🟢 PROTECTION ON" + ("" if protection else " (par défaut)"))
    rula = pose.get("rula") if pose else None
    c2.metric("RULA en direct", f"{rula}" if rula is not None else "—",
              help="1–2 acceptable · 3–4 à surveiller · 5–6 à changer bientôt · 7 tout de suite")
    lat = sorted(latences)[len(latences) // 2] if latences else None
    c3.metric("Latence posture (médiane)", f"{lat * 1000:.0f} ms" if lat is not None else "—",
              help="Objectif J8 : < 500 ms")
    c4.metric("Cobot", f"{cobot.get('task', '—')} {cobot.get('etat', '')}" if cobot else "—",
              help="Dernier état publié par le cobot sur cobot/etat")

    g, d = st.columns([1, 1])
    with g:
        st.subheader("Posture de l'opérateur")
        points = pose.get("points") if pose else None
        if isinstance(points, list) and len(points) >= 18:
            st.plotly_chart(figure_squelette(points), width="stretch", key="squelette")
            vue = pose.get("vue", "?")
            st.caption(f"{pose.get('pseudo', '?')} · vue de {vue}"
                       + ("" if pose.get("fiable") else " · ⚠️ squelette douteux"))
        else:
            st.info("Pas de posture reçue (vision/pose_service.py lancé ?)")
    with d:
        st.subheader("Cobot")
        if ordre:
            st.write(f"Dernier ordre : **{ordre.get('task')} {ordre.get('action')}** "
                     f"(seq {ordre.get('seq')}, vitesse {ordre.get('speed')})")
            st.caption("Signé HMAC : " + ("oui" if "sig" in ordre else "**NON**"))
        else:
            st.info("Pas encore d'ordre (control/controleur.py lancé ?)")
        st.subheader("Alertes de sécurité")
        if alertes:
            st.dataframe([{"heure": h, "type": t, "détail": x} for h, t, x in alertes[:10]],
                         hide_index=True, width="stretch")
            n = sum(1 for _, t, _ in alertes if t in ATTAQUES)
            st.caption(f"{n} attaque(s) bloquée(s) depuis l'ouverture de l'IHM")
        else:
            st.success("Aucune alerte")


@st.fragment(run_every=5)
def plan_et_mesures():
    """Ce qui change lentement : le plan homme / cobot et les bilans RULA (toutes les 5 s)."""
    with etat.verrou:
        plan = etat.plan
    con = base_lecture()
    rula = {t: v["rula"] for t, v in TACHES_EXEMPLE.items()}
    bilans, journal = [], []
    if con is not None:
        try:
            rula.update(store.dernier_rula(con))
            bilans = store.lire_bilans(con)[-10:]
            journal = store.lire_alertes(con, 10)
        except sqlite3.Error:
            pass
        finally:
            con.close()

    st.subheader("Plan homme / cobot")
    if plan:
        taches = {t: {**TACHES_EXEMPLE[t], "rula": rula.get(t, 1)} for t in TACHES_EXEMPLE}
        affectation = {t: plan["affectation"].get(t, "homme") for t in taches}
        m1, m2, m3, m4 = st.columns(4)
        m1.metric("Mode", "fatigue" if plan.get("mode") == "fatigue" else "normal")
        m2.metric("Homme", f"{plan.get('t_homme', '—')} s", help="Doit rester ≤ takt 60 s")
        m3.metric("Cobot", f"{plan.get('t_cobot', '—')} s", help="Doit rester ≤ takt 60 s")
        av, ap = plan.get("charge_avant"), plan.get("charge_apres")
        if isinstance(av, (int, float)) and isinstance(ap, (int, float)):
            m4.metric("Charge homme (RULA × durée)", f"{ap:.0f}", f"-{baisse(av, ap)} %", delta_color="inverse")
        st.plotly_chart(figure_gantt(taches, affectation), width="stretch", key="gantt")
    else:
        st.info("Pas encore de plan (optim/service_optim.py ou optim/publier_plan.py)")

    g, d = st.columns(2)
    with g:
        st.subheader("Derniers bilans RULA (base)")
        if bilans:
            st.dataframe([{"opérateur": p, "tâche": t, "quand": q, "RULA moyen": round(m, 2), "RULA max": x}
                          for p, t, q, m, x, _ in reversed(bilans)], hide_index=True, width="stretch")
        else:
            st.info("Aucun bilan enregistré")
    with d:
        st.subheader("Journal de sécurité (base)")
        if journal:
            st.dataframe([{"quand": q, "type": t, "détail": x} for q, t, x in journal],
                         hide_index=True, width="stretch")
        else:
            st.info("Journal vide (lance python -m hmi.journal)")


direct()
st.divider()
plan_et_mesures()
