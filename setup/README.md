# OBS és Klippelő Setup Útmutató

Ez a mappa az OBS Studio replay buffer és az opcionális külső segédeszközök sablonjait tartalmazza.

> **Újdonság:** A Klippelő Program webes alkalmazás már **beépített, Windows és Linux kompatibilis OBS klip szortírozót** tartalmaz. A legtöbb felhasználónak elég a Klippelő Program **Beállítások** menüjében kiválasztani az **OBS Studio** módot és megadni az OBS kimeneti mappáját — külön háttérszolgáltatás telepítése nem szükséges.

---

## 1. Hogyan működik OBS módban?

1. **OBS Studio** a beállított mappába (pl. `~/Videos/OBS/Incoming` vagy `C:\Users\<Nev>\Videos\OBS\Incoming`) menti a Replay Buffer fájlokat.
2. **Klippelő Program beépített szortírozója**:
   - figyeli az OBS kimeneti mappáját,
   - Windows-on Win32 API-val, Linux X11-en `xprop`-pal lekéri az aktív ablakot,
   - felismeri a Steam könyvtárakból (és a manuális listából) a futó játékot,
   - a klipet átteszi a `<Klip gyökér>/<Játék neve>/`, `Film/` vagy `Discord/` mappába,
   - a játék-azonosítót (`.klipper-origin.json`) melléírja az automatikus téma-tag tanuláshoz.
3. **OBS módban** a Klippelő Program alapértelmezés szerint a böngészőfül bezárása után is futva marad a háttérben, hogy játék közben is élőben felismerje a futó játékot. A Beállításokban ez bármikor kikapcsolható, vagy a program egy kattintással leállítható.

---

## 2. Opcionális OBS segédletek ebben a mappában

- [`scripts/obs_save_15s_replay.lua`](scripts/obs_save_15s_replay.lua): OBS Lua szkript, amellyel 35 mp-es replay bufferből pontos 15 mp-es (`_15s`) és 30 mp-es klipeket lehet menteni. Az OBS **Tools → Scripts** menüjében tölthető be, a `Replay folder` tulajdonságban állítható be a mentési mappa.
- [`config/klipper-settings.json`](config/klipper-settings.json): Sablon a Klipper beállításfájljához (`~/.config/Klipper/settings.json` Linuxon, `%APPDATA%\Klipper\settings.json` Windows-on).
- [`desktop/Klipper_Web.desktop`](desktop/Klipper_Web.desktop): Linux asztali indító sablon (a `/path/to/Klippelo_Program` részeket cseréld le a saját útvonaladra).
- [`scripts/obs-clip-sorter.py`](scripts/obs-clip-sorter.py) és [`scripts/klipper_obs_sorter/`](scripts/klipper_obs_sorter/): Önálló Python szortírozó Linux X11-re (ha valaki a beépített C# szortírozó helyett külön systemd szolgáltatásként szeretné futtatni).

---

## 3. Saját játék-aliasok hozzáadása a beépített szortírozóhoz

A Steam-játékokat a program automatikusan felismeri. Ha nem-Steames játékhoz vagy egyedi folyamatnévhez szeretnél saját mappanevet adni, hozz létre egy `obs-sorter-games.json` fájlt a Klipper adatkönyvtárában (`~/.config/Klipper/obs-sorter-games.json` vagy `%APPDATA%\Klipper\obs-sorter-games.json`):

```json
[
  {
    "name": "Játék Neve",
    "aliases": ["ProcessName", "WindowTitleRészlet"]
  }
]
```
