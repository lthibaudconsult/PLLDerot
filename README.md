# PLLDerot — driver ASCOM ESATTO + ARCO avec dérotation de champ (alt-az, PWI4)

Un seul serveur ASCOM (`ASCOM.PLLDerot.exe`) qui expose trois appareils dans NINA :

| Appareil ASCOM | ProgID | Rôle |
|---|---|---|
| **Focuser** « PLLDerot ESATTO » | `ASCOM.PLLDerot.Focuser` | Mise au point ESATTO (remplace le driver PrimaLuceLab) |
| **Rotator** « PLLDerot ARCO » | `ASCOM.PLLDerot.Rotator` | Rotateur ARCO + dérotation automatique |
| **Switch** « PLLDerot Contrôle dérotation » | `ASCOM.PLLDerot.Switch` | Activer/désactiver la dérotation depuis une séquence NINA, voir son état |

Focuser et rotateur partagent le même port COM : utilisez **les deux** depuis ce driver, pas le driver PrimaLuceLab en parallèle.

## Installation

1. Fermez PLAY et NINA.
2. Double-cliquez sur **`dist\PLLDerot-Setup-1.0.exe`** et acceptez la demande administrateur. L'installateur :
   - copie le driver dans `C:\Program Files (x86)\Common Files\ASCOM\Rotator\PLLDerot` ;
   - l'enregistre auprès d'ASCOM ;
   - l'ajoute à « Applications installées ».
3. **Désinstallation** : Paramètres Windows → Applications installées → « PLLDerot », ou `PLLDerot-Uninstall.exe` dans le dossier d'installation.
4. **Réinstaller une nouvelle version** : relancez simplement le setup. L'ancienne version est remplacée et les réglages sont conservés.

L'installateur fonctionne sur n'importe quel PC Windows qui a ASCOM Platform (.NET Framework 4.8 est inclus dans Windows 10/11). Il ne demande ni Visual Studio ni outil de compilation.

**Pour développeurs :**
- `make-setup.ps1` recompile le driver et régénère l'installateur. Il demande les Build Tools Visual Studio.
- `build.ps1` compile seulement le driver.
- `install.ps1` est l'ancienne méthode d'installation par script.
- Le dossier `lib\` n'est pas versionné : copiez-y `ASCOM.Astrometry.dll`, `ASCOM.Attributes.dll`, `ASCOM.DeviceInterfaces.dll`, `ASCOM.Exceptions.dll` et `ASCOM.Utilities.dll` (installés avec [ASCOM Platform](https://ascom-standards.org/)) ainsi que `Newtonsoft.Json.dll` (NuGet).

## Réglages (bouton « Réglages » du rotateur dans NINA)

- **Port COM de l'ESATTO**.
- **Adresse API PWI4** : `http://127.0.0.1:8220` par défaut. Le bouton **Tester PWI4** affiche suivi / pointage / RA-Dec / latitude et l'angle parallactique ; faites-le une fois avec PWI4 ouvert.
- **Activer la dérotation** : coché, elle démarre seule dès que la monture suit. Elle se met en pause pendant les pointages et reprend ensuite.
- **Inverser le sens**.
- Avancé : période de boucle (1 s), Kp, Ki, vitesse max (200"/s comme PLAY), journal détaillé.
- **Focuser ESATTO** : backlash (pas) et mode nuit (LEDs éteintes).
  - Ces deux valeurs sont enregistrées dans l'ESATTO lui-même.
  - Elles ne sont modifiables que lorsque le focuser ou le rotateur est connecté dans NINA.

### Focuser
- **Fonctions disponibles** : position absolue, déplacement, arrêt, course maximale et température de la sonde externe.
- **Compensation de température du firmware (TempComp)** : elle s'active depuis NINA si elle a été calibrée dans PLAY. Sinon, elle est signalée comme indisponible.
- **Calibration** : si l'ESATTO demande une calibration, la connexion est refusée avec un message explicite (même comportement que le driver PrimaLuceLab).
- **Non repris** : le second focuseur (configuration double ESATTO).

### Sécurité câbles (codée en dur)
La « position initiale » est la position de l'ARCO au démarrage de la dérotation sur une cible (ou après un cadrage demandé par NINA).
Dès que l'ARCO a tourné de **180°** depuis cette position, ou s'approche de **±179,5° mécaniques**, il s'arrête, **revient à la position initiale**, puis la dérotation reprend.
Une pose en cours à ce moment-là sera filée : le champ tourne alors de 180°, ce que l'empilement gère sans souci.
Les petits déplacements (dithering, < 0,5°) ne changent pas la position initiale.

### Retour anti-câble entre deux poses (pour ne pas perdre de brute)
Réglages : cochez « Retour anti-câble entre deux poses » (coché par défaut), puis indiquez la **durée de la pose la plus longue** de la séquence.

1. **Anticipation.** Le driver calcule ce que la rotation de champ va consommer pendant une pose complète (pose max + 60 s, +30 %).
   - Quand il ne reste plus assez de course avant la limite, il passe « **retour en attente** » (switch 8 = 1) et continue la dérotation : la pose en cours se termine normalement.
2. **Signal NINA.** Dans la séquence, ajoutez **juste après l'instruction de pose, dans la même boucle**, l'instruction **Set Switch Value** → « Fin de pose (retour anti-câble si nécessaire) » = **1**.
   - Si aucun retour n'est en attente, l'instruction se termine immédiatement.
   - Si un retour est en attente, l'ARCO revient à sa position initiale et la dérotation redémarre. L'instruction ne se termine qu'à ce moment-là, donc **NINA ne lance pas la pose suivante avant**.
3. **Utilisez une boucle avec une pose par passage.** Une instruction unique qui enchaîne N poses n'envoie le signal qu'à la fin des N poses : le retour ne pourrait pas se placer entre elles.
4. **Sécurité.** La limite dure des 180° reste active : si le signal n'arrive pas à temps (pose plus longue que prévu, instruction oubliée), l'ARCO revient quand même à la limite, comme avant.

## Utilisation dans NINA

- Équipement → Focuser : *PLLDerot ESATTO* ; Rotator : *PLLDerot ARCO* ; Switch : *PLLDerot Contrôle dérotation*.
- La position affichée par NINA reste fixe pendant la dérotation, ce qui permet à « Solve & Rotate » de fonctionner normalement. Un cadrage relance la dérotation à partir du nouvel angle.
- Séquenceur : instruction **Set Switch Value** sur « Dérotation activée » (1 = on, 0 = off), et sur « Fin de pose » après chaque pose (voir plus haut).
- Switches en lecture : dérotation en cours, retour anti-câble en cours, course depuis la position initiale, erreur de suivi, vitesse ARCO, retour anti-câble en attente.
- La fenêtre du serveur (barre des tâches) montre l'état en direct et le journal. Les journaux complets sont dans `Documents\ASCOM\Logs PLLDerot\`.

## Premier essai sur le matériel (recommandé)

1. **De jour, caméra branchée mais câbles surveillés.** Lancez PWI4, connectez la L-350, puis le Rotator dans NINA. La dérotation doit rester décochée.
2. Réglages → **Tester PWI4** : vérifiez la latitude, la longitude et le suivi.
3. Pointez une étoile ou une cible de nuit, dans le ciel est, à environ 40-60° de hauteur, et activez le suivi. Cochez la dérotation.
4. La fenêtre du serveur doit afficher « Dérotation active » avec une vitesse de quelques "/s.
5. **Vérifiez le sens** : faites une pose de 2-3 min. Si les étoiles filent en arc, le sens est faux : cochez « Inverser le sens » et recommencez. Le sens par défaut reprend la convention de PLAY.
6. Testez le retour anti-câble une fois :
   - faites un cadrage NINA à environ +170° ;
   - laissez tourner ;
   - vérifiez que l'ARCO revient à la position initiale sans tendre les câbles.

## Ce qui a été vérifié / ce qui ne l'a pas été

- **Vérifié hors matériel** (`tests\run-tests.ps1`, 54 tests sur le vrai code, avec un faux PWI4 et un ESATTO + ARCO simulés) :
  - retour entre deux poses : attente pendant la pose, retour au signal « Fin de pose », instruction bloquée jusqu'à la reprise ;
  - focuser : déplacement, arrêt, limites, température, TempComp, backlash, LEDs, refus si non calibré ;
  - calcul d'angle, comparé à une formule indépendante ;
  - suivi de la rotation de champ, avec moins de 3" d'erreur ;
  - position stable pour NINA ;
  - inversion du sens ;
  - pause pendant les pointages et à l'arrêt du suivi ;
  - activation et désactivation ;
  - retour 180° vers la position initiale ;
  - cadrage et Sync.
- **Non vérifié** :
  - le comportement réel de l'ESATTO et de l'ARCO, en particulier la lecture groupée MOT2 (un repli en requêtes simples est prévu) et la commande de vitesse `MOVE SPEED_ARCSEC` (reprise de PLAY) ;
  - les noms exacts des clés PWI4 de votre version (plusieurs variantes sont essayées : utilisez « Tester PWI4 ») ;
  - le sens de rotation réel sur votre train optique ;
  - l'enregistrement COM et l'intégration NINA.

## Origine (analyse de PLAY 1.9.8 et du driver ASCOM PrimaLuceLab 3.7)

- **Protocole série** : 115200 bauds 8N1, CRLF, JSON `{"req":{"get|set|cmd":{...}}}` → `{"res":{...}}`.
  - Focuser : `MOT1` (`ABS_POS_STEP`, `GOTO`, `CAL_MAXPOS`, `STATUS.MST`, `MOT_STOP`).
  - ARCO : `MOT2` (`POSITION_DEG`, `ABS_POS_DEG`, `MOVE_ABS`, `MOVE_MEC`, `SYNC_POS`, `MOVE.SPEED_ARCSEC`, `REVERSE`, `CAL_MODEL`).
  - Activation : `ARCO=1`. Calibration : `ARCO_LEDBLINKSTATUS` (contient `calrestart_` si une calibration est nécessaire).
- **Dérotation PLAY** (`TelescopeManager.exe`, `MyTelescope.ParallacticAngle`), toutes les secondes :
  - angle `p = atan2(-sin H, sin δ cos H − cos δ tan φ)` avec `H = RA − LST` ;
  - erreur = `(p − p0)` − rotation ARCO ;
  - vitesse ARCO += 0,35·e[n] − 0,3·e[n−1], plafond 200"/s.
- **Ce driver** garde la même convention d'angle, mais ajoute une vitesse anticipée (feed-forward) et un correcteur PI. Il corrige aussi le plafond de vitesse de PLAY, qui forçait +200"/s même en sens négatif.
- Le code de ce dépôt est une réécriture indépendante : il ne contient aucun code ni binaire PrimaLuceLab.
