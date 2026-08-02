#!/bin/bash
# Remove OBS sentinel files to prevent "Crash Detected" dialog on autostart
rm -f /home/balazs/.var/app/com.obsproject.Studio/config/obs-studio/.sentinel/*

OBS_LOG_DIR=/home/balazs/.var/app/com.obsproject.Studio/config/obs-studio/logs

# 1. Videokartya-driver ellenorzese. Ha a host NVIDIA driver frissult, a flatpak
#    GL kiterjesztes hianyzik, es az OBS nem tud elindulni - ez potolja.
/home/balazs/Scripts/obs-driver-guard.sh

# 2. Enkoder-helyreallitas (korabban ez csak az obs-wrapper.sh-ban volt, vagyis
#    csak kezi inditaskor futott le). Amikor az NVENC atmenetileg nem erheto el
#    (tipikusan driverfrissites utan), az OBS atirja a sajat configjat szoftveres
#    kodolora, es akkor is ugy marad, amikor a driver mar rendben van.
OBS_PROFILE=/home/balazs/.var/app/com.obsproject.Studio/config/obs-studio/basic/profiles/Untitled/basic.ini
if [ -f "$OBS_PROFILE" ]; then
    sed -i \
        -e 's/^Encoder=.*/Encoder=obs_nvenc_h264_tex/' \
        -e 's/^StreamEncoder=.*/StreamEncoder=nvenc/' \
        -e 's/^RecEncoder=.*/RecEncoder=obs_nvenc_h264_tex/' \
        -e 's/^RecRB=.*/RecRB=true/' \
        "$OBS_PROFILE"
fi

# 3. Az OBS "Desktop Audio" forrasa az easyeffects_sink.monitor-t veszi fel.
#    Ha az EasyEffects meg nem indult el, a sink nem letezik es a felvett
#    asztali hangsav NEMA lenne - ezert megvarjuk (max 30 masodperc).
for _ in $(seq 1 30); do
    pactl list short sinks 2>/dev/null | grep -q 'easyeffects_sink' && break
    sleep 1
done

# 4. Ellenorzo figyelo: ha a replay buffer nem indul el, arrol szolni KELL,
#    kulonben eszrevetlenul marad, hogy nem keszul klipp.
previous_log=$(ls -t "$OBS_LOG_DIR"/*.txt 2>/dev/null | head -1)
(
    for _ in $(seq 1 60); do
        sleep 2
        newest=$(ls -t "$OBS_LOG_DIR"/*.txt 2>/dev/null | head -1)
        # Amig nem jott letre az uj inditas naploja, nincs mit ellenorizni.
        [ -z "$newest" ] && continue
        [ "$newest" = "$previous_log" ] && continue
        if grep -q "Replay Buffer Start" "$newest"; then
            exit 0
        fi
    done
    command -v notify-send >/dev/null 2>&1 && notify-send -a "OBS" -u critical \
        "FIGYELEM: az OBS replay buffer nem indult el" \
        "Nem keszul klipp. Ellenorizd az OBS-t es a naplot:
$OBS_LOG_DIR"
) &

# 5. Start OBS Studio in replay buffer mode
flatpak run com.obsproject.Studio --startreplaybuffer --minimize-to-tray
