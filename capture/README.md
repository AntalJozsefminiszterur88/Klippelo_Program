# klipper-capture — beépített rögzítő

Natív (C++17 + FFmpeg) képernyő- és hangrögzítő motor a Klippelő Program „Beépített rögzítő” módjához. A backend (`BuiltInCaptureHostedService`) indítja és felügyeli; a motor folyamatosan kódol egy memóriában tartott visszajátszási pufferbe, és gyorsbillentyűre vagy parancsra az utolsó N másodpercet mp4-be írja.

> **Állapot:** az első változat úgy készült, hogy a szerző gépén nem volt fordító. A kód **még nem volt lefordítva és futtatva** — az első fordításnál fordítási hibákra, az első futásnál hibákra számítani kell. A lenti ellenőrzőlista a kipróbálás sorrendje.

## Felépítés

| Mappa | Tartalom |
| --- | --- |
| `core/` | IPC (soronkénti JSON), kódoló (hardveres, szoftveres tartalékkal), hangkeverő, csomag-gyűrűpuffer, mp4 író, motor |
| `win/` | DXGI Desktop Duplication + D3D11 videoprocesszor, WASAPI loopback és mikrofon, `WH_KEYBOARD_LL` gyorsbillentyű |
| `linux/` | KMS/DMA-BUF rögzítés (`klipper-kms-helper` + EGL/GLES), X11 (XShm) tartalék, PulseAudio/PipeWire hang, XInput2 gyorsbillentyű |
| `scripts/` | Kiadási build szkriptek (a GitHub workflow hívja őket) |

Adatút (v1): GPU-s rögzítés → GPU-s színkonverzió NV12-re → egy kis visszaolvasás → hardveres kódoló rendszermemóriás bemenettel (NVENC / AMF / QSV / VAAPI, majd `libx264`/`libopenh264`). Ez „kevés másolásos”, nem szigorúan zero-copy; a gyártónkénti zero-copy út későbbi finomítás.

## Fordítás Linuxon

Rendszer-FFmpeg kell, **5.1 vagy újabb** (a kód a 6.1–8.x API-ra készült), a fejlesztői csomagokkal:

```bash
# Debian / Ubuntu (24.04+; a 22.04 FFmpeg 4.4-e túl régi)
sudo apt install build-essential cmake pkg-config \
  libavcodec-dev libavformat-dev libavutil-dev libswresample-dev libswscale-dev \
  libdrm-dev libegl1-mesa-dev libgles2-mesa-dev libpulse-dev \
  libx11-dev libxext-dev libxrandr-dev libxfixes-dev libxi-dev

# Arch / CachyOS / Manjaro
sudo pacman -S --needed base-devel cmake ffmpeg libdrm libglvnd libpulse \
  libx11 libxext libxrandr libxfixes libxi

# Fedora (a teljes kodekkészlethez az RPM Fusion ffmpeg csomagja kell)
sudo dnf install gcc-c++ cmake pkgconf-pkg-config ffmpeg-devel libdrm-devel \
  mesa-libEGL-devel mesa-libGLES-devel pulseaudio-libs-devel \
  libX11-devel libXext-devel libXrandr-devel libXfixes-devel libXi-devel
```

```bash
cmake -S capture -B capture/build -DCMAKE_BUILD_TYPE=Release
cmake --build capture/build --parallel
```

A `web/start.sh` ugyanezt megteszi magától, ha van `cmake` (sikertelen fordítás nem állítja meg a programot; újrapróbálás: `./start.sh --rebuild`). A backend a `capture/build/klipper-capture` fájlt magától megtalálja; más helyről a `KLIPPER_CAPTURE_PATH` környezeti változóval adható meg.

Futáskor kell még a `pactl` (az eszközlistához és az alapértelmezett eszköz követéséhez) — PipeWire alatt a `pipewire-pulse` adja.

### Képernyő-jogosultság (KMS)

A gyors út a KMS: a `klipper-kms-helper` adja át a képernyő framebufferét DMA-BUF-ként. Ehhez egyszer jogosultság kell:

```bash
sudo setcap cap_sys_admin+ep capture/build/klipper-kms-helper
```

A felületen ugyanezt az „Engedély megadása” gomb végzi (`pkexec`). Engedély nélkül a motor az X11 (XShm) tartalékra vált — az működik, de lassabb, és Wayland alatt nem lát natív Wayland ablakokat. A segédprogram újrafordítása vagy felülírása törli az engedélyt (a frissítő ezért a változatlan fájlt nem írja felül).

A segédprogram szándékosan apró: csak a libdrm-et linkeli, és csak annyit tud, hogy a kért csatlakozó aktuális framebufferének fájlleíróit átadja a szülő folyamatnak.

### Wayland

- Kép: a KMS út Wayland alatt is működik (a kompozitor alatt olvas).
- Gyorsbillentyű: az XInput2 figyelő Waylanden csak XWayland ablakokban lát billentyűt. Megoldás: az asztali környezet saját gyorsbillentyűjéhez kötni
  `curl -X POST "http://127.0.0.1:5188/api/capture/save?kind=short"` (illetve `kind=long`).
- Portál (xdg-desktop-portal / PipeWire) alapú rögzítés nincs az első változatban.

## Fordítás Windowson

Kell: Visual Studio 2022 Build Tools (C++), CMake, és egy „shared” FFmpeg csomag (`include/`, `lib/*.lib`, `bin/*.dll` — pl. a BtbN `win64-lgpl-shared` buildje).

```powershell
cmake -S capture -B capture\build -A x64 "-DFFMPEG_ROOT=C:\path\to\ffmpeg-shared"
cmake --build capture\build --config Release --parallel
Copy-Item C:\path\to\ffmpeg-shared\bin\*.dll capture\build\Release\
```

A `web\start.ps1` ugyanezt megteszi, ha a `KLIPPER_FFMPEG_ROOT` környezeti változó a csomagra mutat. A kiadott (Release) csomagban a motor és az FFmpeg DLL-ek készen benne vannak a `capture\` mappában.

## Kiadás

A `.github/workflows/release.yml` mindkét rendszerre lefordítja a motort (Linuxon `ubuntu:22.04` konténerben, hogy régebbi glibc-vel is elinduljon), mellé teszi a BtbN LGPL FFmpeg könyvtárait, és a csomag `capture/` mappájába rakja. A legfrissebb FFmpeg kiadási ágat választja; rögzíteni a `KC_FFMPEG_SERIES` repó-változóval lehet (pl. `n8.0`).

## Hová kerülnek a klipek

Beépített módban a motor a klipgyökér rejtett `.klipper-incoming` mappájába ír (`<név>.mp4.part`, a végén átnevezve), onnan a meglévő szortírozó viszi a klipet az éppen futó játék mappájába. Fájlnév: `Replay yyyy-MM-dd_HH-mm-ss[_15s].mp4` — az időbélyeg a klip **vége** (az összefűzés ebből számol). A rövid klip neve megkapja a hosszát (`_15s`), a hosszúé nem. A kézi felvétel neve `..._rec.mp4`.

## IPC protokoll (v1)

Soronként egy JSON objektum. Parancs a stdin-re, válasz és esemény a stdout-ra, ember által olvasható napló a stderr-re. A motor kilép, ha a stdin bezárul.

Parancsok (`{"cmd": "...", "id": n, ...}`), mindegyikre válasz jön: `{"event":"reply","id":n,"ok":true|false,"error":"..."}`.

| Parancs | Paraméter | Válasz többlete |
| --- | --- | --- |
| `hello` | – | `protocol`, `version`, `platform` |
| `list_devices` | – | `devices: { monitors, audioOutputs, audioInputs }` |
| `start` | `config` (lásd lent) | – |
| `stop` | – | – |
| `save_replay` | `seconds`, `suffix`, `trigger` | – (az eredmény a `replay_saved` esemény) |
| `start_recording` / `stop_recording` | – | `path` (és `seconds`) |
| `reconnect_audio` | – | – |
| `quit` | – | – |

Események: `ready`, `status` (500 ms-onként: állapot, FPS, eldobott képkockák, puffer, kódoló, hangszintek), `replay_saved`, `save_failed`, `recording_stopped`, `warning` (`code: "hotkeys_unavailable"`), `log`, `error`.

A `start` konfigurációja:

```json
{
  "outputDir": "/klipek/.klipper-incoming",
  "filePrefix": "Replay",
  "replay": { "bufferSeconds": 35 },
  "video": { "monitor": "", "fps": 60, "codec": "h264", "bitrateKbps": 12000, "maxHeight": 0, "drawCursor": true, "backend": "auto" },
  "audio": { "systemEnabled": true, "systemDevice": "", "systemVolume": 1.0, "micEnabled": true, "micDevice": "", "micVolume": 1.0, "bitrateKbps": 192, "offsetMs": 0 },
  "hotkeys": [ { "keys": "PageDown", "seconds": 15, "suffix": "_15s" }, { "keys": "PageUp", "seconds": 30, "suffix": "" } ],
  "chime": { "enabled": true, "device": "", "volume": 0.5 },
  "linux": { "kmsHelperPath": "/.../klipper-kms-helper" }
}
```

A billentyűnevek a böngésző `KeyboardEvent.code` nevei (`PageDown`, `F9`, `KeyK`), módosítókkal: `Ctrl+Shift+KeyK`. Monitor azonosító: Windowson a DXGI eszköznév (`\\.\DISPLAY1`), Linuxon a DRM csatlakozó neve (`DP-1`); üres = elsődleges.

Kézi kipróbálás a backend nélkül:

```bash
printf '{"cmd":"hello","id":1}\n{"cmd":"list_devices","id":2}\n' | capture/build/klipper-capture
```

## Ami az első változatból kimaradt

- „Csak akkor rögzítsen, ha játék van előtérben” kapcsoló (most a mód bekapcsolásától fut).
- Wayland portál alapú rögzítés; Windows Graphics Capture (most DXGI Desktop Duplication).
- Windowson a mentési hangjelzés kizárása a rögzített hangból (Linuxon külön kimenetre tehető).
- Gyártónkénti zero-copy kódolás, HDR, elforgatott kijelző, KMS overlay síkok.
- Több hangsáv (szándékosan egy kevert sáv van: az előnézet, a vágás és az összefűzés ezt várja).

## Kipróbálási ellenőrzőlista

1. **Fordítás** hibák és új figyelmeztetések nélkül (GCC és MSVC).
2. `hello` és `list_devices` kézzel (lásd fent): a monitorok és a hangeszközök helyesek.
3. Beállítások → **Beépített rögzítő** → mentés: az állapotsáv „Rögzít”, az FPS a célérték körül, az eldobott képkockák száma nem nő.
4. Kódoló: a sávban a várt hardveres kódoló látszik (`h264_nvenc` / `h264_vaapi` / `h264_amf` / `h264_qsv`), nem a szoftveres tartalék.
5. Linux: engedély nélkül `x11`, az „Engedély megadása” után `kms` a rögzítési mód.
6. Mentés gyorsbillentyűvel és a sáv gombjaival: 15 és 30 mp-es klip, helyes hossz (legfeljebb +1 mp), a fájlnév formátuma stimmel, a klip a játék mappájába kerül.
7. A klip lejátszható a böngészős előnézetben, vágható, két egymást követő klip összefűzhető.
8. Hang: rendszerhang és mikrofon is hallható, szinkronban a képpel; a szintmérők mozognak; a hangerő-csúszkák hatnak.
9. Eszközváltás menet közben: fejhallgató be/ki, alapértelmezett eszköz váltása, EasyEffects indítása/leállítása — a hang néhány másodpercen belül visszajön.
10. Hangjelzés: megszólal mentéskor; Linuxon külön kimenetre téve nem kerül bele a következő klipbe.
11. Felbontás- vagy monitorváltás, teljes képernyős játék indítása/bezárása, zárolás és feloldás: a rögzítés magától helyreáll.
12. Alvás és ébredés (a `PipeWireMicResumeGuard` mellett): a kép és a mikrofon is visszajön.
13. A motor kilövése (`kill`, Feladatkezelő): a backend pár másodpercen belül újraindítja; a backend leállításakor nem marad árva `klipper-capture` folyamat.
14. Üresjárat: minden fül bezárva, „fusson a háttérben” bekapcsolva — a rögzítés tovább megy, a gyorsbillentyű ment.
15. Automatikus indítás gépinduláskor: böngésző nélkül indul, rögzít, szortíroz.
16. **Tartós teszt:** 4–8 óra folyamatos futás játékkal — a memóriahasználat nem nő, a hang-kép szinkron nem csúszik el, a mentések végig működnek.
17. Frissítés (Release telepítés): a frissítő felülírja a motort, Linuxon a KMS engedély megmarad, ha a segédprogram nem változott.
