"""Base SQLite d'ErgoShare : bilans par tâche, JAMAIS d'image. Purge automatique après 30 jours."""
import json
import re
import secrets
import sqlite3
import time
from pathlib import Path

ICI = Path(__file__).resolve().parent
BASE = ICI.parent / "data" / "ergoshare.db"      # data/ est ignoré par Git
DUREE_GARDE = 30 * 86400                          # 30 jours, en secondes
FORMAT_PSEUDO = re.compile(r"OP-[0-9A-F]{4}")     # OP + 4 caractères hexa : jamais un nom


def nouveau_pseudo():
    """Pseudonyme au hasard, ex. OP-7F3A : il ne contient rien du nom de l'opérateur."""
    return "OP-" + secrets.token_hex(2).upper()


def pseudo_valide(pseudo):
    return isinstance(pseudo, str) and FORMAT_PSEUDO.fullmatch(pseudo) is not None


def ouvrir(chemin=BASE):
    """Ouvre la base (la crée si besoin) et supprime tout de suite les vieilles mesures."""
    chemin = Path(chemin)
    chemin.parent.mkdir(exist_ok=True)
    con = sqlite3.connect(chemin)
    con.executescript((ICI / "schema.sql").read_text(encoding="utf-8"))
    purger(con)
    return con


def purger(con, maintenant=None):
    """Règle vie privée : on efface les mesures de plus de 30 jours. Rend le nombre de lignes effacées."""
    limite = (maintenant or time.time()) - DUREE_GARDE
    n = con.execute("DELETE FROM mesure WHERE ts < ?", (limite,)).rowcount
    con.commit()
    return n


def enregistrer_bilan(con, pseudo, bilan, ts=None):
    """Range le bilan d'une tâche. Les « ? » protègent contre l'injection SQL.
    Le pseudonyme est revérifié ICI (défense en profondeur) : la base n'accepte que OP-XXXX."""
    if not pseudo_valide(pseudo):
        raise ValueError(f"Pseudonyme refusé : {pseudo!r} (attendu OP-XXXX, ex. OP-7F3A)")
    con.execute(
        "INSERT INTO mesure (pseudo, tache_id, ts, angles, rula_moyen, rula_max, images) "
        "VALUES (?, ?, ?, ?, ?, ?, ?)",
        (pseudo, bilan["tache"], ts or time.time(), json.dumps(bilan.get("angles", {})),
         bilan["rula_moyen"], bilan["rula_max"], bilan["images"]),
    )
    con.commit()


def enregistrer_alerte(con, alerte):
    """J7 - Journal de sécurité : range une alerte du cobot (type, détail, heure). Rend False si refusée."""
    type_, detail, ts = alerte.get("type"), alerte.get("detail", ""), alerte.get("ts")
    if not isinstance(type_, str) or not re.fullmatch(r"[a-z_]{1,30}", type_) or not isinstance(detail, str):
        return False                                  # ne jamais croire un message : format strict
    if not isinstance(ts, (int, float)) or abs(ts - time.time()) > 3600:
        ts = time.time()                              # heure absente ou absurde : on note l'heure de réception
    con.execute("INSERT INTO alerte (ts, type, detail) VALUES (?, ?, ?)", (ts, type_, detail[:300]))
    con.commit()
    return True


def lire_alertes(con, n=20):
    return con.execute(
        "SELECT datetime(ts, 'unixepoch', 'localtime'), type, detail FROM alerte ORDER BY ts DESC, id DESC LIMIT ?", (n,)
    ).fetchall()


def lire_bilans(con):
    return con.execute(
        "SELECT pseudo, tache_id, datetime(ts, 'unixepoch', 'localtime'), rula_moyen, rula_max, images "
        "FROM mesure ORDER BY ts"
    ).fetchall()

def ecrire_taches(con, taches):
    """Remplit la table tache. INSERT OR REPLACE : relancer ne crée pas de doublon."""
    con.executemany(
        "INSERT OR REPLACE INTO tache (id, nom, duree_h, duree_c, faisable_cobot) VALUES (?, ?, ?, ?, ?)",
        [(t, v["nom"], v["d_h"], v["d_c"], v["faisable"]) for t, v in taches.items()],
    )
    con.commit()


def lire_taches(con):
    lignes = con.execute("SELECT id, nom, duree_h, duree_c, faisable_cobot FROM tache ORDER BY id").fetchall()
    return {i: {"nom": n, "d_h": dh, "d_c": dc, "faisable": f} for i, n, dh, dc, f in lignes}


def dernier_rula(con):
    """RULA moyen de la DERNIÈRE mesure de chaque tâche (les plus récentes écrasent les anciennes)."""
    return dict(con.execute("SELECT tache_id, rula_moyen FROM mesure ORDER BY ts").fetchall())


def enregistrer_plan(con, plan):
    con.execute(
        "INSERT INTO plan (ts, affectation, rula_avant, rula_apres, t_homme, t_cobot) VALUES (?, ?, ?, ?, ?, ?)",
        (plan["ts"], json.dumps(plan["affectation"]), plan["rula_avant"], plan["rula_apres"],
         plan["t_homme"], plan["t_cobot"]),
    )
    con.commit()
def dernier_plan(con):
    """Le plan le plus récent, ou None s'il n'y en a pas encore."""
    ligne = con.execute(
        "SELECT affectation, rula_avant, rula_apres, t_homme, t_cobot FROM plan ORDER BY ts DESC LIMIT 1"
    ).fetchone()
    if ligne is None:
        return None
    return {"affectation": json.loads(ligne[0]), "rula_avant": ligne[1], "rula_apres": ligne[2],
            "t_homme": ligne[3], "t_cobot": ligne[4]}

if __name__ == "__main__":
    # Petit test sur une base À PART (test.db), pour ne pas salir la vraie.
    test = ICI.parent / "data" / "test.db"
    test.unlink(missing_ok=True)
    con = ouvrir(test)
    pseudo = nouveau_pseudo()
    print("Pseudonyme :", pseudo)
    enregistrer_bilan(con, pseudo, {"tache": "T1", "rula_moyen": 3.94, "rula_max": 5, "images": 444})
    enregistrer_bilan(con, pseudo, {"tache": "T2", "rula_moyen": 2.1, "rula_max": 3, "images": 300},
                      ts=time.time() - 31 * 86400)         # une mesure « vieille de 31 jours »
    print("Avant purge :", lire_bilans(con))
    print("Lignes purgées :", purger(con))
    print("Après purge :", lire_bilans(con))
    con.close()
    test.unlink()