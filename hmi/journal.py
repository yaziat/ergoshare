"""J7 - Journal de sécurité : range CHAQUE alerte du cobot (securite/alerte) dans la table `alerte` de la base.
Après un incident, on peut ainsi reconstituer ce qui s'est passé, et quand. L'IHM du J8 l'affichera.
Usage :  python -m hmi.journal          (tourne en continu, Ctrl+C pour arrêter)
         python -m hmi.journal --voir   (affiche les 20 dernières alertes, sans broker)
Compte HMI en lecture seule (ACL) ; mot de passe : ERGO_HMI_PASS (jamais dans le code)."""
import json
import queue
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from db import store


def voir(con):
    lignes = store.lire_alertes(con)
    if not lignes:
        print("Journal vide.")
    for quand, type_, detail in reversed(lignes):
        print(f"{quand}  {type_:<15} {detail}")


def main():
    con = store.ouvrir()
    if "--voir" in sys.argv:
        voir(con)
        return
    from common.mqtt_securise import connecter
    boite = queue.Queue()                             # le fil réseau dépose, le fil principal écrit dans SQLite
    client = connecter("hmi", "journal")
    avant = client.on_connect

    def connecte(c, u, flags, rc, prop):
        avant(c, u, flags, rc, prop)
        c.subscribe("securite/alerte", qos=1)          # (re)abonnement à chaque (re)connexion

    client.on_connect = connecte
    client.on_message = lambda c, u, m: boite.put(m.payload)
    client.subscribe("securite/alerte", qos=1)
    print("Journal de sécurité : j'écoute securite/alerte… (Ctrl+C pour arrêter)")
    try:
        while True:
            try:
                brut = boite.get(timeout=1)
            except queue.Empty:
                continue
            try:
                alerte = json.loads(brut)
            except ValueError:
                alerte = None
            if isinstance(alerte, dict) and store.enregistrer_alerte(con, alerte):
                print(f"[{alerte.get('type')}] {alerte.get('detail', '')}")
            else:
                print("Alerte ignorée : format invalide")
    except KeyboardInterrupt:
        pass
    finally:
        client.loop_stop()
        client.disconnect()


if __name__ == "__main__":
    main()
