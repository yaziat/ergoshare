"""J7 - Signature HMAC-SHA256 des ordres du cobot.
Le contrôleur signe chaque ordre avec une clé secrète ; Unity recalcule la signature avec la même clé.
Sans la clé, impossible de fabriquer un ordre valide. Un seul octet changé -> signature différente.
La clé est dans config/hmac.key (ignoré par git), JAMAIS dans le code."""
import hashlib
import hmac
import json
from pathlib import Path

FICHIER_CLE = Path(__file__).resolve().parent.parent / "config" / "hmac.key"
MARQUE = b',"sig":"'          # la signature est toujours le DERNIER champ du message


def lire_cle(fichier=FICHIER_CLE):
    """Clé secrète : 64 caractères hexadécimaux (32 octets) -> bytes."""
    cle = bytes.fromhex(fichier.read_text(encoding="ascii").strip())
    if len(cle) < 32:
        raise ValueError("Clé HMAC trop courte : 32 octets minimum")
    return cle


def corps(ordre):
    """JSON canonique : clés triées, sans espaces -> toujours les mêmes octets pour le même ordre."""
    return json.dumps(ordre, sort_keys=True, separators=(",", ":")).encode("utf-8")


def signer(ordre, cle):
    """Message à publier : le JSON de l'ordre + "sig" ajouté À LA FIN.
    Unity retire ce dernier champ et vérifie la signature sur exactement les octets reçus."""
    brut = corps(ordre)
    sig = hmac.new(cle, brut, hashlib.sha256).hexdigest()
    return brut[:-1] + MARQUE + sig.encode("ascii") + b'"}'


def verifier(message, cle):
    """Même vérification que Unity (pour les tests et la console d'attaques). True / False."""
    i = message.rfind(MARQUE)
    if i < 0 or not message.endswith(b'"}'):
        return False
    brut = message[:i] + b"}"
    recue = message[i + len(MARQUE):-2]
    attendue = hmac.new(cle, brut, hashlib.sha256).hexdigest().encode("ascii")
    return hmac.compare_digest(attendue, recue)       # comparaison en temps constant


if __name__ == "__main__":
    # Vecteur de test PARTAGÉ avec Unity : clé de TEST publique (jamais la vraie), ordre fixe.
    cle_test = bytes(range(32))
    ordre = {"seq": 1, "ts": 1700000000.5, "task": "T1", "action": "approcher",
             "target": [57, -139, 120, -71, -90, 0], "speed": 0.5, "duree": 0}
    message = signer(ordre, cle_test)
    print(message.decode())
    print("ordre intact   ->", verifier(message, cle_test))
    falsifie = message.replace(b'"speed":0.5', b'"speed":1.0')
    print("ordre modifié  ->", verifier(falsifie, cle_test))
    print("mauvaise clé   ->", verifier(message, bytes(32)))