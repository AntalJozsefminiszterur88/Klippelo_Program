# Klippelő setup — teljes visszaállítás a semmiből

Ez a mappa a **teljes OBS-alapú klippelő rendszer** beállításait tartalmazza, és
azt írja le, hogyan lehet egy üres gépen (pl. SSD-csere után) újra összerakni.

Azért van a Klipper Pro repóban, mert a kettő szorosan összefügg: **ezt a
rendszert a Klipper Pro olvassa** — az itt keletkező klippeket listázza,
nevezi el és tölti fel a szerverre. A Klipper Pro önmagában használhatatlan,
ha a klippek nem készülnek el, és ez a setup önmagában értelmetlen, ha nincs
mivel kezelni a kimenetét.

> **Fontos:** az itt lévő konfigurációk a szerző gépére vannak szabva.
> Minden abszolút útvonalat és minden hangeszköz-azonosítót át kell nézni új
> gépen — a végén külön fejezet sorolja fel, hogy pontosan mit.

---

## 1. Mit csinál a rendszer

```
                    ┌──────────────────────────────────────────┐
   PageUp / PageDown│ OBS Studio (flatpak, replay buffer)      │
   ────────────────►│  35 mp-es folyamatos puffer               │
                    │  Display Capture: DP-0 (bal monitor)     │
                    │  Desktop Audio: easyeffects_sink.monitor │
                    │  Mikrofon: easyeffects_source            │
                    └──────────────┬───────────────────────────┘
                                   │ Replay ...mp4
                                   ▼
                    ┌──────────────────────────────────────────┐
                    │ obs_save_15s_replay.lua (OBS szkript)    │
                    │  PageUp:   az utolsó 30 mp kivágása      │
                    │  PageDown: az utolsó 15 mp kivágása      │
                    │  visszajelző hang a HANGKÁRTYÁRA         │
                    └──────────────┬───────────────────────────┘
                                   │ …/OBS klippek/Incoming/
                                   ▼
                    ┌──────────────────────────────────────────┐
                    │ obs-clip-sorter.py (systemd user service)│
                    │  játék → játék mappa                      │
                    │  VLC a felvett monitoron → Film           │
                    │  minden más → Discord                     │
                    └──────────────┬───────────────────────────┘
                                   │ …/OBS klippek/<kategória>/
                                   ▼
                    ┌──────────────────────────────────────────┐
                    │ Klipper Pro (ez a repó)                  │
                    │  elnevezés, címkézés, feltöltés          │
                    └──────────────────────────────────────────┘
```

Gyorsbillentyűk:

| Billentyű | Mit csinál |
|---|---|
| `PageUp` | Mentés + a **pontosan utolsó 30 mp** kivágása, a hosszú fájl törlése (az eredeti fájlnéven marad) |
| `PageDown` | Mentés + a **pontosan utolsó 15 mp** kivágása, a hosszú fájl törlése (`_15s` a névben) |

> A puffer szándékosan 35 mp, nem 30: a replay buffer csak **egész GOP-okat**
> tud eldobni, ezért a tartalma a (RecRBTime − kulcskocka-táv) és a RecRBTime
> között fűrészfogazik — 30 mp-es pufferből 25,8–30 mp hosszú klipp jött volna
> (mérve: 26–29,4 mp, soha nem 30). A 35 mp-es puffer garantáltan ≥ 30,8 mp-et
> tartalmaz, amiből a szkript ffmpeg-gel vág pontos hosszút.

---

## 2. Előfeltételek

- Ubuntu-alapú rendszer **Cinnamon** asztallal (Linux Mint), **X11** munkamenet
  (nem Wayland — az `xdotool`/`xprop`/XSHM képernyőrögzítés X11-et igényel).
- **NVIDIA** videokártya a gyári driverrel (a rendszer NVENC-cel kódol).
- **Két monitor.** A referenciagépen:
  - `DP-0` — **elsődleges, bal oldal, x 0–1919 — ezt rögzíti az OBS**
  - `HDMI-0` — jobb oldal, x 1920–3839
- PipeWire hangrendszer (pipewire-pulse kompatibilitással).
- Külön adathordozó a felvételeknek.

A referenciagép lemezei:

| Eszköz | Típus | Partíció | Fájlrendszer | Csatolva | Szerepe |
|---|---|---|---|---|---|
| `nvme0n1` KINGSTON SA2000M8500G 466 G | SSD | `nvme0n1p2` | ext4 | `/` | rendszer, home, programok |
| `sda` TOSHIBA DT01ACA200 1,8 T | HDD | `sda4` „Felvételek" | **NTFS** | `/media/balazs/Felvételek` | **klippek, exportok, Klipper metaadat** |
| `sdb` TOSHIBA HDWD120 1,8 T | HDD | `sdb2` „HDD(2TB)" | ext4 | `/media/balazs/HDD(2TB)` | egyéb adat |

> A felvételi meghajtó **NTFS** (ntfs-3g, felhasználói térben). Működik — a
> szükséges atomi felülíró átnevezést (`rename`) is támogatja, amivel a
> Klipper az annotációs fájlt írja, és a fájlok `balazs:balazs` tulajdonúak
> lesznek a `user_id=0` mount-opció ellenére. Cserébe lassabb, mint egy natív
> ext4, és nincsenek rajta valódi Unix jogosultságok. Az `sda` lemezen a régi
> Windows-partíciók (SYSTEM, Recovery image) is megmaradtak.

Ellenőrzés:

```bash
echo "$XDG_SESSION_TYPE"          # x11 kell legyen
nvidia-smi --query-gpu=driver_version,name --format=csv,noheader
xrandr --listmonitors             # melyik monitor van hol
pactl info | grep "Server Name"   # PipeWire
```

---

## 3. Csomagok

```bash
sudo apt install flatpak xdotool wmctrl x11-utils ffmpeg vlc \
                 libnotify-bin python3 python3-numpy
flatpak remote-add --if-not-exists flathub \
    https://dl.flathub.org/repo/flathub.flatpakrepo
```

> `wmctrl` csak kényelmi eszköz. **A szortírozó szándékosan nem használja**
> ablakpozíció lekérdezésére — lásd a 10. fejezet csapdáit.

---

## 4. OBS telepítése és az NVIDIA GL kiterjesztés

```bash
flatpak install --system flathub com.obsproject.Studio
flatpak install --system flathub com.obsproject.Studio.Plugin.SceneSwitcher
flatpak install --system flathub com.obsproject.Studio.Plugin.SourceRecord
```

**A legfontosabb lépés**, ami nélkül az OBS el sem indul: a flatpaknak a host
NVIDIA driverrel **pontosan egyező** GL kiterjesztés kell.

```bash
VER=$(nvidia-smi --query-gpu=driver_version --format=csv,noheader | tr -d ' ')
flatpak install --system flathub "org.freedesktop.Platform.GL.nvidia-${VER//./-}"
```

Például az `580.173.02` driverhez az `org.freedesktop.Platform.GL.nvidia-580-173-02`
tartozik. Ezt a `scripts/obs-driver-guard.sh` minden indításkor automatikusan
ellenőrzi és pótolja — lásd a 8. fejezetet.

---

## 5. EasyEffects — a hangútvonal

```bash
flatpak install --system flathub com.github.wwmm.easyeffects
```

Indítsd el egyszer, hogy létrejöjjön a konfigmappája, majd:

```bash
cp config/easyeffectsrc \
   ~/.var/app/com.github.wwmm.easyeffects/config/easyeffects/db/easyeffectsrc
```

Ez a fájl a rendszer **kulcsa**. A lényeges rész:

```ini
[StreamOutputs]
blocklist=spotify,paplay
outputDevice=alsa_output.pci-0000_00_1f.3.analog-stereo
```

Miért számít ez:

- Az EasyEffects **minden** alkalmazás hangját a saját `easyeffects_sink`-jébe
  tereli, és az OBS ennek a **monitorát** rögzíti.
- A `blocklist`-en lévő alkalmazások hangja **nem megy át** az EasyEffects-en,
  tehát **nem kerül bele a klippekbe**. A `paplay` azért van rajta, mert a
  klippelés visszajelző hangját játssza (lásd lent), a `spotify` pedig azért,
  hogy a zene ne kerüljön a klippekbe.
- Az EasyEffects **nem a dconf-ból olvas** (a 8.x verzió óta), hanem ebből a
  fájlból. A dconf-ba írt kulcsokat figyelmen kívül hagyja.
- Az `outputDevice` **gépfüggő** — új gépen a `pactl list short sinks`
  kimenetéből kell kitölteni.

Állítsd be, hogy bejelentkezéskor induljon (`autostartOnLogin=true` a fájlban),
és ellenőrizd:

```bash
pactl list short sinks | grep easyeffects_sink   # léteznie kell
```

---

## 6. Mappaszerkezet

```bash
mkdir -p "/media/balazs/Felvételek/OBS klippek/Incoming"
cp assets/save_sound.oga "/media/balazs/Felvételek/OBS klippek/Incoming/"
```

A kategóriamappákat (`Discord`, `Film`, játéknevek) a szortírozó hozza létre
magától.

---

## 7. Szkriptek

```bash
mkdir -p ~/Scripts ~/.local/bin
cp scripts/start_obs_replay.sh scripts/obs-driver-guard.sh \
   scripts/obs_save_15s_replay.lua ~/Scripts/
cp scripts/obs-wrapper.sh scripts/obs-clip-sorter.py ~/.local/bin/
cp -r scripts/klipper_obs_sorter ~/.local/bin/
chmod +x ~/Scripts/start_obs_replay.sh ~/Scripts/obs-driver-guard.sh \
         ~/.local/bin/obs-wrapper.sh
cp config/obs-clip-sorter.json ~/.config/
```

| Fájl | Szerepe |
|---|---|
| `start_obs_replay.sh` | **A fő belépési pont.** Driver-ellenőrzés → enkóder-javítás → EasyEffects bevárása → replay-figyelő → OBS indítás |
| `obs-driver-guard.sh` | Pótolja a hiányzó NVIDIA GL kiterjesztést, és riaszt, ha nem sikerül |
| `obs_save_15s_replay.lua` | OBS-szkript: pontos 30 és 15 mp-es vágás + visszajelző hang |
| `obs-clip-sorter.py` | Kategóriamappákba rendezi a klippeket. Soha nem áll le hibára, és lemezre menti a függőben lévő klippeket — lásd a csapdák közt |
| `obs-wrapper.sh` | Régi kézi indító; a feladatát átvette a `start_obs_replay.sh` |

---

## 8. Mit véd a `start_obs_replay.sh`

A videokártya-driver frissítése **kétféleképpen** teszi tönkre az OBS-t, és a
szkript mindkettőt kezeli:

1. **Hiányzó flatpak GL kiterjesztés** → nincs OpenGL, az OBS el sem indul.
   Az `obs-driver-guard.sh` kiolvassa a host driververziót, és ha a hozzá
   tartozó kiterjesztés nincs telepítve, előbb rendszerszintre, majd
   felhasználói szintre próbálja telepíteni. Ha egyik sem megy, **kritikus
   asztali értesítést** küld a kézi paranccsal.
2. **Az OBS átírja a saját configját szoftveres kódolóra**, amikor az NVENC
   átmenetileg nem elérhető — és akkor is úgy marad, amikor a driver már jó.
   Ezért a szkript minden indításkor visszaállítja a `basic.ini`-ben az
   `Encoder`, `StreamEncoder`, `RecEncoder` és `RecRB` sorokat.

Ezen felül:

- Megvárja, amíg az `easyeffects_sink` létrejön. Enélkül, ha az OBS hamarabb
  indulna, a felvett **asztali hangsáv néma** lenne.
- Elindít egy figyelőt, ami 2 percig várja a `Replay Buffer Start` sort az OBS
  naplójában, és riaszt, ha nem jön meg — így nem marad észrevétlen, hogy nem
  készül klipp.

---

## 9. OBS konfiguráció visszamásolása

Indítsd el egyszer az OBS-t, hogy létrejöjjön a mappaszerkezete, majd **zárd
be** (különben kilépéskor felülírja, amit bemásolsz):

```bash
OBS=~/.var/app/com.obsproject.Studio/config/obs-studio
cp -r obs/basic obs/global.ini obs/user.ini "$OBS/"
mkdir -p "$OBS/plugin_config/obs-websocket"
cp obs/plugin_config/obs-websocket/config.json "$OBS/plugin_config/obs-websocket/"
```

> Az obs-websocket jelszava a repóban **ki van takarva**. A szerver alapból ki
> van kapcsolva (`server_enabled: false`); ha bekapcsolod, adj neki saját jelszót.

Ezt követően az OBS-ben ellenőrizd/állítsd be:

- **Tools → Scripts** → add hozzá: `~/Scripts/obs_save_15s_replay.lua`
- **Settings → Audio → Desktop Audio** → **Easy Effects Sink**
  (ez a legfontosabb — lásd a 10. fejezetet)
- **Settings → Audio → Mic/Aux** → `easyeffects_source`
- **Settings → Hotkeys** → `Replay Buffer.Save` = `PageUp`,
  `Save 15s Replay` = `PageDown`
- **Settings → Output** → az enkóder `NVIDIA NVENC H.264`

A `basic.ini` lényeges beállításai (ezek már benne vannak a másolt fájlban):

| Kulcs | Érték | Jelentés |
|---|---|---|
| `Mode` | `Advanced` | speciális kimeneti mód |
| `RecRB` | `true` | replay buffer bekapcsolva |
| `RecRBTime` | `35` | 35 mp-es puffer — **szándékosan több a 30-nál**, lásd a gyorsbillentyűk alatti magyarázatot |
| `Encoder`, `RecEncoder` | `obs_nvenc_h264_tex` | NVENC hardveres kódolás |
| `RecFilePath` | `…/OBS klippek/Incoming` | ide kerülnek a nyers klippek |
| `FPSCommon` | `60` | 60 fps |

---

## 10. Automatikus indítás

**OBS** — asztali bejegyzésekkel:

```bash
cp desktop/*.desktop ~/.local/share/applications/
mkdir -p ~/.config/autostart
cp desktop/obs-studio-replay.desktop ~/.config/autostart/
update-desktop-database ~/.local/share/applications
```

A `com.obsproject.Studio.desktop` szándékosan `NoDisplay=true`, hogy a menüben
**csak az „OBS Replay Buffer"** jelenjen meg — a nyers flatpak indító megkerülné
az összes fenti védelmet.

**Szortírozó** — systemd user service:

```bash
mkdir -p ~/.config/systemd/user
cp systemd/obs-clip-sorter.service ~/.config/systemd/user/
systemctl --user daemon-reload
systemctl --user enable --now obs-clip-sorter.service
```

> A szortírozót a **systemd** tartja életben (`Restart=always`), **nem** az
> autostart `.desktop`. Ha kézzel indítod, duplikátumot kapsz, és két példány
> versenyezne ugyanazon a mappán. Mindig `systemctl --user restart
> obs-clip-sorter.service`. Napló: `journalctl --user -u obs-clip-sorter -f`.
>
> Ezért **ne** tegyél a szortírozóhoz autostart `.desktop`-ot. A referenciagépen
> egy ilyen (`~/.config/autostart/obs-clip-sorter.desktop`) sokáig ott lapult a
> systemd unit mellett; 2026-08-05-én törölve lett, hogy egyértelmű legyen a
> gazda.

---

## 11. Klipper Pro

A Klipper a metaadatait (beállítások, annotációk, indexképek) alapból az
`~/.config/Klipper` mappában tárolja, ami a **rendszerlemezen** van. A
referenciagépen ez át van irányítva a felvételi HDD-re, hogy a videókhoz
tartozó minden adat egy helyen, egy meghajtón legyen:

```bash
mkdir -p "/media/balazs/Felvételek/Klipper"
cp config/klipper-settings.json "/media/balazs/Felvételek/Klipper/settings.json"
ln -s "/media/balazs/Felvételek/Klipper" ~/.config/Klipper

cd web && ./start.sh          # http://127.0.0.1:5188
```

### Indítás és leállás

A Klipper Pro **kizárólag a parancsikonról indul**, nincs autostartja és nincs
systemd unitja:

```bash
cp desktop/Klipper_Web.desktop ~/Desktop/
```

Három dolog, amit a `web/start.sh` intéz, és ami nem magától értetődő:

- **Nincs konzolablak.** A parancsikonban `Terminal=false`. Ilyenkor a szkript
  nem tudna hová írni, ezért a teljes kimenet ide megy:
  `~/.local/state/klipper-pro/start.log`. Ha az indítás vagy a backend elszáll,
  arról `notify-send` értesítés szól — különben a hiba nyomtalanul eltűnne.
- **Saját böngészőablak az elsődleges monitoron.** Nem `xdg-open`-nel nyitjuk
  meg, mert az a meglévő böngészőablakba tenne egy fület: az egyrészt a rossz
  monitoron nyílna, másrészt összekeveredne a felhasználó többi füle a
  programmal. Alapból az **Opera** nyitja saját ablakban — nem azért, mert az
  helyezi el a legjobban (épp ellenkezőleg, lásd a csapdákat), hanem mert a
  klippek H.264 videóját **ez játssza le a legjobban**; a Firefox Linuxon
  akadozik rajta. Felülbírálható: `KLIPPER_WEB_BROWSER=google-chrome ./start.sh`.
- **A backend leáll az utolsó fül bezárásakor.** Nem marad a gépen háttérben
  futó szerver. A jelzés a már meglévő SSE-kapcsolat
  (`/api/events/source-root`): amíg él, van nyitva fül.

| `WebUi` beállítás | Alap | Mit csinál |
|---|---|---|
| `ShutdownWhenIdle` | `true` | leálljon-e, ha nincs nyitva fül |
| `IdleShutdownSeconds` | `30` | ennyit vár az utolsó fül bezárása után (egy F5 is elejti a kapcsolatot) |
| `StartupGraceSeconds` | `90` | ennyit vár induláskor az első csatlakozásra; ha senki nem jön, akkor sem marad futva |

**Miért szimlink és nem beállítás:** a metaadat helyét az `AppDataPaths`
osztály az `ApplicationData` rendszermappából vezeti le, és ugyanezt használja
az asztali Klipper.App is. Ha csak a webes indítónak adnánk más útvonalat, a
két felület külön adatbázist látna. A szimlinket viszont minden folyamat
követi, akárhogyan indul.

A `settings.json` mezői:

| Mező | Jelentés |
|---|---|
| `sourceRootPath` | a klippek gyökere, amit a galéria listáz |
| `exportRootPath` | ide kerülnek a kivágott, feltöltésre váró videók |
| `serverUrl` | a feltöltési szerver |

> Az indexképek forgólemezről töltődnek, ezért a galéria első megnyitása
> lassabb, mint SSD-ről lenne. Ez tudatos döntés: minden videóhoz tartozó adat
> ugyanazon a meghajtón van. Az indexképek bármikor újragenerálhatók a
> klippekből, tehát nem pótolhatatlanok.

---

## 12. Ellenőrzés

```bash
# 1. Az OBS azt a sinket veszi fel, amit kell (Source: az easyeffects_sink.monitor id-ja)
pactl list source-outputs | grep -A3 "Desktop Audio"
pactl list short sources | grep easyeffects_sink

# 2. A visszajelző hang NEM az EasyEffects-en megy (a hardver sinken kell maradnia)
paplay --device=alsa_output.pci-0000_00_1f.3.analog-stereo \
       "/media/balazs/Felvételek/OBS klippek/Incoming/save_sound.oga" &
sleep 1; pactl list sink-inputs | grep -B3 paplay

# 3. A szortírozó fut, pontosan egy példányban
systemctl --user is-active obs-clip-sorter.service
pgrep -c -f obs-clip-sorter.py     # 1 legyen

# 4. A driver-őr elégedett
~/Scripts/obs-driver-guard.sh; echo "kilépési kód: $?"   # 0 a jó

# 5. Éles próba: nyomj kétszer PageDown-t 5 másodperc különbséggel.
#    A második klippben NEM lehet benne az első visszajelző hangja.
```

---

## 13. Csapdák — mért tények, ne vezesd le újra

1. **A visszajelző hang a KÖVETKEZŐ klippbe kerül bele, nem abba, amit mentesz.**
   A replay buffer folyamatosan fut, ezért a mentés *után* megszólaló hang még
   30 másodpercig a pufferben marad. A megoldás az, hogy a hang megkerüli az
   EasyEffects-et: `paplay --device=<hardver sink>`, plusz a `paplay` rajta van
   az EasyEffects blocklistján. **Nem** az OBS-forrás némítása a megoldás — az
   ~1 mp játékhang-kiesést okozna.

2. **A `wmctrl -lxG` hibás x koordinátákat ad** (a jobb monitor ablakaira 3840-et
   1920 helyett). Ablakpozícióhoz **mindig** `xdotool getwindowgeometry --shell`.
   A `wmctrl -i -r` viszont **hexa** ablakazonosítót vár, az `xdotool` pedig
   decimálisat ad: decimálissal a `wmctrl` 0-val tér vissza, de nem csinál semmit.
   Konverzió: `printf '0x%08x' "$id"`.

3. **A szortírozó a klippkészítés versenyhelyzetétől omlott össze, és ilyenkor
   klipp veszett el.** Az OBS Lua szkript a mentés után átnevezi, majd törli a
   nyers felvételt, így a fájl eltűnhet a szortírozó `scandir` és `stat` hívása
   között: `FileNotFoundError`, a folyamat kilép. Egy hónap alatt **24-szer**
   fordult elő. A valódi kár nem az összeomlás volt (a systemd 2 mp alatt
   visszaindítja), hanem hogy induláskor a `process_existing_on_start: false`
   miatt az `Incoming`-ban talált fájlok „már láttam" jelölést kaptak, és
   **soha többé nem lettek elrendezve**. Három dolog javítja:
   a fájlonkénti feldolgozás hibatűrő, a fő ciklus semmilyen kivételre nem áll
   le, és a függőben lévő klippek ablak-kontextusa lemezre kerül
   (`~/.local/state/obs-clip-sorter/pending.json`), így az újraindulás
   folytatja, ahol abbahagyta. Végső hálóként az `orphan_adopt_seconds` (60)
   után az is mappába kerül, amiről semmilyen állapot nincs.

4. **Ablakpozíció böngészőnként:** a Chromium-félék (Chrome, Chromium, Brave)
   futó példány mellett is betartják a `--window-position` kapcsolót, az ablak
   eleve a jó monitoron nyílik. Az **Opera figyelmen kívül hagyja** (kimérve:
   `--window-position=0,0` mellett is a második monitoron nyílt), a **Firefoxnak
   nincs ilyen kapcsolója**, viszont megjegyzi az utolsó ablaka helyét. Ezért az
   utólagos áthelyezés (`place_on_primary_monitor_if_needed`) nem elhagyható —
   Operával ez ~300 ms, és láthatóan átugrik az ablak. Ezt tudatosan vállaljuk,
   mert a videólejátszás fontosabb: a Firefox Linuxon gyengén birkózik meg a
   klippek H.264 videójával.
   Áthelyezéskor **ne** méretezz a monitor nyers méretére (1920×1080): a valódi
   munkaterület a panelek miatt kisebb (1920×1033), és a túlméretezett ablakban
   a böngésző tartalma levágva jelenik meg, sőt be is fagyhat. A maximalizálást
   bízd a `wmctrl`-re.

5. **Az OBS a bal, elsődleges monitort (DP-0) rögzíti.** Az OBS naplója írja ki:
   `xshm-input: Geometry 1920x1080 @ 0,0`. A szortírozó `capture_monitor`
   beállításának ezzel kell egyeznie, különben a VLC-felismerés rossz monitort
   figyel.

6. **Az EasyEffects 8.x nem a dconf-ból olvas**, hanem az `easyeffectsrc`
   fájlból. A dconf-ba írt `process-all-outputs` / `blocklist` kulcsok némán
   hatástalanok.

7. **A `flathub` remote mindkét telepítésben létezik** (system és user), ezért
   minden `flatpak` parancsnál meg kell adni a `--system` vagy `--user`
   kapcsolót — enélkül a flatpak visszakérdez, és nem-interaktív futásban
   elhasal.

8. **A Klipper Pro törli azoknak a klippeknek a nevét, amiknek a fájlja nincs a
   helyén** (`LoadAndPruneAnnotationsAsync`). Az annotációk **relatív útvonal**
   szerint vannak kulcsolva, ezért ha a klippeket az appon kívül mozgatod vagy
   átnevezed, a nevek elvesznek. Ha a klipp fel volt töltve a szerverre, a
   `POST /api/workspace/sync-metadata` visszahozza őket (tartalom-hash alapján,
   ami független az útvonaltól) — ha nem volt feltöltve, végleg elvesznek.
   **Mozgatás előtt mindig legyen mentés a `~/.config/Klipper/annotations/`
   mappáról.**

9. **A klippek elnevezése és a szortírozás sorrendje számít.** A szortírozó a
   klipp *megjelenésének* pillanatában dönti el a kategóriát az akkor aktív
   ablak alapján — utólag nem javítja.

---

## 14. Amit új gépen át KELL írni

| Hol | Mit |
|---|---|
| `config/easyeffectsrc` | `outputDevice` — a valódi hangkártya sink neve |
| `scripts/obs_save_15s_replay.lua` | `sound_device`, `sound_path`, `replay_dir` |
| `scripts/start_obs_replay.sh` | `OBS_PROFILE`, `OBS_LOG_DIR`, felhasználónév |
| `scripts/obs-driver-guard.sh` | naplófájl útvonala |
| `scripts/obs-wrapper.sh` | a config útvonala |
| `config/obs-clip-sorter.json` | `incoming_dir`, `output_root`, `capture_monitor`, Steam-könyvtárak |
| `systemd/obs-clip-sorter.service` | `DISPLAY`, `XAUTHORITY`, a szkript útvonala |
| `desktop/*.desktop` | `Exec` sorok |
| `obs/basic/profiles/Untitled/basic.ini` | `RecFilePath`, `FFFilePath`, `MonitoringDeviceId` |
| `obs/basic/scenes/Untitled.json` | `DesktopAudioDevice1` és `AuxAudioDevice1` eszközazonosítói |
| `config/klipper-settings.json` | `sourceRootPath`, `exportRootPath` |
| `~/.config/Klipper` szimlink | a metaadat célmappája a felvételi meghajtón |

> **Az `exportRootPath` mindig nagy, forgólemezes tárolóra mutasson**, és a
> `sourceRootPath`-on **kívülre** — különben a Klipper a saját exportjait is
> klippként listázná. A referenciagépen:
> `sourceRootPath = /media/balazs/Felvételek/OBS klippek`,
> `exportRootPath = /media/balazs/Felvételek`, tehát az exportok a
> `/media/balazs/Felvételek/Export videok` mappába kerülnek.

## A szortírozó moduljai

Az `obs-clip-sorter.py` a korábbi belépési pont marad. Az `klipper_obs_sorter/`
csomag külön kezeli a konfigurációt, az ablakfigyelést, a játék- és
filmfelismerést, a függő klipek tárolását, a rendezést és a parancssori indítást.
Telepítéskor a teljes csomagot a belépési pont mellé kell másolni.
