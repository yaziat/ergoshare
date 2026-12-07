"""J4 - Gantt avant / après : qui fait quoi, et quand, pendant un cycle."""
import sys
from pathlib import Path

import plotly.graph_objects as go

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from db import store
from optim.optimiseur import TACHES_EXEMPLE, TAKT, baisse, charge_homme


def couleur(rula):
    """Vert = léger, orange = à surveiller, rouge = pénible (niveaux d'action RULA)."""
    rula = round(rula, 1)   # même arrondi que l'étiquette : « 2.0 » affiché = vert
    return "#2e7d32" if rula <= 2 else "#ef6c00" if rula <= 4 else "#c62828"


def figure_gantt(taches, affectation, takt=TAKT):
    """taches = {id: {"nom", "d_h", "d_c", "rula"}}, affectation = {id: "homme" / "cobot"}"""
    lignes = {"Avant : homme seul": [(t, taches[t]["d_h"]) for t in taches],
              "Après : homme": [(t, taches[t]["d_h"]) for t in taches if affectation[t] == "homme"],
              "Après : cobot": [(t, taches[t]["d_c"]) for t in taches if affectation[t] == "cobot"]}
    fig = go.Figure()
    for ligne, liste in lignes.items():
        debut = 0
        for t, duree in liste:          # les tâches d'une même ligne se suivent
            fig.add_trace(go.Bar(
                y=[ligne], x=[duree], base=[debut], orientation="h",
                marker_color=couleur(taches[t]["rula"]), text=f"{t} ({taches[t]['rula']:.1f})",
                textposition="inside", showlegend=False,
                hovertext=f"{taches[t]['nom']} : {debut}–{debut + duree} s, RULA {taches[t]['rula']:.1f}",
                hoverinfo="text"))
            debut += duree
    fig.add_vline(x=takt, line_dash="dash", line_color="black", annotation_text=f"takt {takt} s")
    fig.update_layout(title="ErgoShare : répartition homme / cobot sur un cycle",
                      xaxis_title="temps (s)", barmode="overlay", height=350,
                      yaxis={"categoryorder": "array", "categoryarray": list(lignes)[::-1]})
    return fig


if __name__ == "__main__":
    base = store.ouvrir()
    taches = store.lire_taches(base)
    plan = store.dernier_plan(base)
    if not taches or plan is None:
        raise SystemExit("Pas encore de plan : lance d'abord optim/service_optim.py")
    rula = {t: v["rula"] for t, v in TACHES_EXEMPLE.items()}
    rula.update(store.dernier_rula(base))       # mêmes RULA que l'optimiseur
    base.close()
    for t in taches:
        taches[t]["rula"] = rula.get(t, 1)
    avant = charge_homme(taches, list(taches))
    apres = charge_homme(taches, [t for t, qui in plan["affectation"].items() if qui == "homme"])
    print(f"Dernier plan : homme {plan['t_homme']} s, cobot {plan['t_cobot']} s, "
          f"charge homme {avant} -> {apres} (-{baisse(avant, apres)} %)")
    figure_gantt(taches, plan["affectation"]).show()   # s'ouvre dans le navigateur, aucun fichier gardé