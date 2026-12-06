"""Base SQLite d'ErgoShare : bilans par tâche, JAMAIS d'image. Purge automatique après 30 jours."""
import json
import secrets
import sqlite3
import time
from pathlib import Path

ICI = Path(__file__).resolve().parent
BASE = ICI.parent / "data" / "ergoshare.db"      # data/ est ignoré par Git
DUREE_GARDE = 30 * 86400                          # 30 jours, en secondes


def nouveau_pseudo():
    """Pseudonyme au hasard, ex. OP-7F3A : il ne contient rien du nom de l'opérateur."""
    return "OP-" + secrets.token_hex(2).upper()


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
    """Range le bilan d'une tâche. Les « ? » protègent contre l'injection SQL."""
    con.execute(
        "INSERT INTO mesure (pseudo, tache_id, ts, angles, rula_moyen, rula_max, images) "
        "VALUES (?, ?, ?, ?, ?, ?, ?)",
        (pseudo, bilan["tache"], ts or time.time(), json.dumps(bilan.get("angles", {})),
         bilan["rula_moyen"], bilan["rula_max"], bilan["images"]),
    )
    con.commit()


def lire_bilans(con):
    return con.execute(
        "SELECT pseudo, tache_id, datetime(ts, 'unixepoch', 'localtime'), rula_moyen, rula_max, images "
        "FROM mesure ORDER BY ts"
    ).fetchall()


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