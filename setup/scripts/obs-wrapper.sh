#!/bin/bash

CONFIG_FILE="$HOME/.var/app/com.obsproject.Studio/config/obs-studio/basic/profiles/Untitled/basic.ini"

if [ -f "$CONFIG_FILE" ]; then
    # Visszaállítjuk a stream kódolót (AdvOut és Simple)
    sed -i 's/^Encoder=.*/Encoder=obs_nvenc_h264_tex/' "$CONFIG_FILE"
    sed -i 's/^StreamEncoder=.*/StreamEncoder=nvenc/' "$CONFIG_FILE"
    
    # Visszaállítjuk a felvétel kódolót (AdvOut és Simple)
    sed -i 's/^RecEncoder=.*/RecEncoder=obs_nvenc_h264_tex/' "$CONFIG_FILE"
    
    # Replay Buffer bekapcsolása (Advanced Mode: RecRB)
    sed -i 's/^RecRB=.*/RecRB=true/' "$CONFIG_FILE"
fi

# Elindítjuk az OBS-t Flatpak-en keresztül, startreplaybuffer kapcsolóval
exec /usr/bin/flatpak run --branch=stable --arch=x86_64 --command=obs com.obsproject.Studio --disable-shutdown-check --startreplaybuffer "$@"
