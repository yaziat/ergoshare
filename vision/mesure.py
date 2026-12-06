"""Mesure de la pénibilité d'UNE tâche : on accumule les scores RULA entre « démarrer » et « arrêter »."""


class MesureTache:
    def __init__(self):
        self.tache = None          # ex. "T1" ; None = aucune mesure en cours
        self.scores = []           # un score RULA par image fiable
        self.angles = []           # les angles de chaque image fiable (pour la moyenne)

    @property
    def en_cours(self):
        return self.tache is not None

    def demarrer(self, tache):
        self.tache = tache
        self.scores = []
        self.angles = []

    def ajouter(self, score, angles=None):
        if self.en_cours:
            self.scores.append(score)
            if angles:
                self.angles.append(angles)

    def arreter(self):
        """Termine la mesure et rend le bilan de la tâche (ou None si rien n'a été mesuré)."""
        if not self.en_cours:
            return None
        bilan = None
        if self.scores:
            bilan = {
                "tache": self.tache,
                "rula_moyen": round(sum(self.scores) / len(self.scores), 2),
                "rula_max": max(self.scores),
                "images": len(self.scores),
                # angle moyen de chaque partie du corps pendant la tâche
                "angles": {k: round(sum(a[k] for a in self.angles) / len(self.angles), 1)
                           for k in self.angles[0]} if self.angles else {},
            }
        self.tache, self.scores, self.angles = None, [], []
        return bilan