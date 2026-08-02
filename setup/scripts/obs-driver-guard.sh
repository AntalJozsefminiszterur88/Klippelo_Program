#!/bin/bash
# Az OBS flatpakkent fut, es a flatpaknak a host NVIDIA driverrel PONTOSAN egyezo
# org.freedesktop.Platform.GL.nvidia-<verzio> kiterjesztes kell. Amikor a driver
# frissul, ez a kiterjesztes meg nem letezik a gepen, es az OBS nem tud OpenGL-t
# inicializalni -> nem indul el, vagy elindul de nem rogzit.
#
# Ez a szkript az OBS inditasa ELOTT fut, es ha kell, potolja a kiterjesztest.

LOG=/home/balazs/.local/share/obs-driver-guard.log
mkdir -p "$(dirname "$LOG")"

log() { printf '%s  %s\n' "$(date '+%F %T')" "$*" >> "$LOG"; }

notify() {
    # notify() <urgency> <cim> <szoveg>
    command -v notify-send >/dev/null 2>&1 || return 0
    notify-send -a "OBS" -u "$1" "$2" "$3"
}

# 1. A ténylegesen betöltött host driver verziója.
version=$(nvidia-smi --query-gpu=driver_version --format=csv,noheader 2>/dev/null | head -1 | tr -d '[:space:]')
if [ -z "$version" ]; then
    version=$(grep -o '[0-9]\+\.[0-9]\+\.[0-9]\+' /proc/driver/nvidia/version 2>/dev/null | head -1)
fi

if [ -z "$version" ]; then
    log "Nincs NVIDIA driver (vagy nem olvashato) - nincs teendo."
    exit 0
fi

# 580.173.02 -> 580-173-02
extension="org.freedesktop.Platform.GL.nvidia-${version//./-}"

if flatpak info "$extension" >/dev/null 2>&1; then
    log "OK - driver $version, a $extension mar telepitve."
    exit 0
fi

log "HIANYZIK: $extension (host driver: $version). Telepites indul."
notify normal "Videokartya-driver frissult" \
    "Az OBS-hez hianyzo flatpak GL kiterjesztes potlasa folyik: $extension"

# 2. Metaadat-frissites: egy frissen kiadott drivernel a helyi flathub index meg
#    nem ismerne az uj verziot, es a telepites feleslegesen elhasalna.
#    A "flathub" remote MINDKET telepitesben letezik, ezert mindenhol kell a
#    --system / --user kapcsolo, kulonben a flatpak visszakerdez es elhasal.
timeout 300 flatpak update --appstream --system >>"$LOG" 2>&1
timeout 300 flatpak update --appstream --user   >>"$LOG" 2>&1

# 3. Elsokent RENDSZERSZINTRE telepitunk, mert az OBS is ott van, es a tobbi
#    NVIDIA kiterjesztes is oda van telepitve. (Nem sikerult meggyozodni arrol,
#    hogy egy --user kiterjesztest a rendszerszintu app biztosan atvesz, ezert
#    nem tamaszkodunk ra elsokent.) Ez polkit jelszo-ablakot hozhat fel.
if timeout 900 flatpak install --system -y flathub "$extension" >>"$LOG" 2>&1; then
    log "Telepitve (--system): $extension"
    notify normal "OBS: driver-kiterjesztes potolva" "$extension (rendszerszint)"
    exit 0
fi

log "A rendszerszintu telepites nem sikerult, probalkozas --user szinten."

# 4. Tartalek: felhasznaloi telepites, ez nem igenyel jelszot.
if timeout 900 flatpak install --user -y --noninteractive flathub "$extension" >>"$LOG" 2>&1; then
    log "Telepitve (--user): $extension"
    notify normal "OBS: driver-kiterjesztes potolva (felhasznaloi szinten)" \
        "$extension
Ha az OBS megsem indul, telepitsd rendszerszintre:
sudo flatpak install --system flathub $extension"
    exit 0
fi

# 5. Ha semmi nem ment, a felhasznalonak TUDNIA kell rola - ez volt az eredeti panasz.
log "SIKERTELEN a telepites: $extension"
notify critical "FIGYELEM: az OBS nem fog mukodni" \
    "Hianyzik: $extension
Futtasd kezzel:  sudo flatpak install --system flathub $extension"
exit 1
