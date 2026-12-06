-- ErgoShare : base SQLite. JAMAIS d'image : seulement des nombres, sous pseudonyme.
-- (d'après la conception §7 ; « mesure » = un bilan par tâche mesurée)

CREATE TABLE IF NOT EXISTS tache  (id TEXT PRIMARY KEY, nom TEXT, duree_h REAL, duree_c REAL,
                                   faisable_cobot INTEGER);
CREATE TABLE IF NOT EXISTS mesure (id INTEGER PRIMARY KEY, pseudo TEXT, tache_id TEXT, ts REAL,
                                   angles TEXT, rula_moyen REAL, rula_max INTEGER, images INTEGER);
CREATE TABLE IF NOT EXISTS plan   (id INTEGER PRIMARY KEY, ts REAL, affectation TEXT,
                                   rula_avant REAL, rula_apres REAL, t_homme REAL, t_cobot REAL);
CREATE TABLE IF NOT EXISTS ordre  (seq INTEGER PRIMARY KEY, ts REAL, action TEXT, payload TEXT,
                                   sig TEXT, statut TEXT);          -- accepte / refuse
CREATE TABLE IF NOT EXISTS alerte (id INTEGER PRIMARY KEY, ts REAL, type TEXT, detail TEXT);