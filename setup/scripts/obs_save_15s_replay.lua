obs = obslua

local replay_dir = "/media/balazs/Felvételek/OBS klippek/Incoming"
local clip_seconds = 15
local full_clip_seconds = 30
local hotkey_id = obs.OBS_INVALID_HOTKEY_ID

local function shell_quote(value)
    return "'" .. tostring(value):gsub("'", "'\\''") .. "'"
end

local function file_exists(path)
    local f = io.open(path, "r")
    if f then
        f:close()
        return true
    end
    return false
end

local function path_without_extension(path)
    local base, ext = path:match("^(.*)(%.[^./\\]+)$")
    if base and ext then
        return base, ext
    end
    return path, ""
end

local function latest_replay_file()
    local dir = shell_quote(replay_dir)
    local cmd = table.concat({
        "find " .. dir .. " -maxdepth 1 -type f \\(",
        "-iname '*.mp4' -o -iname '*.mkv' -o -iname '*.mov' -o -iname '*.flv' -o -iname '*.ts' -o -iname '*.m4v' -o -iname '*.avi'",
        "\\) -printf '%T@ %p\\n' | sort -nr | head -n 1 | cut -d' ' -f2-",
    }, " ")

    local handle = io.popen(cmd)
    if not handle then
        return nil
    end

    local path = handle:read("*l")
    handle:close()

    if path == nil or path == "" then
        return nil
    end
    return path
end

local pending_15s_saves = 0

-- A visszajelző hangot KÖZVETLENÜL a hangkártyára játsszuk, megkerülve az
-- EasyEffects sinket. Az OBS "Desktop Audio" forrása az easyeffects_sink.monitor-t
-- veszi fel, így a ding hallható marad, de soha nem kerül bele a klippbe.
-- (A replay buffer folyamatosan fut, ezért a mentés UTÁN megszólaló ding
--  egyébként a KÖVETKEZŐ klippbe hallatszana bele.)
local sound_path = "/media/balazs/Felvételek/OBS klippek/Incoming/save_sound.oga"
local sound_device = "alsa_output.pci-0000_00_1f.3.analog-stereo"

local function play_notification_sound()
    os.execute("paplay --device=" .. shell_quote(sound_device) .. " " .. shell_quote(sound_path) .. " &")
end

-- A replay buffer SOHA nem pont annyit tárol, amennyi a RecRBTime: csak egész
-- GOP-okat tud eldobni, ezért a tartalma a (RecRBTime - kulcskocka-táv) és a
-- RecRBTime között fűrészfogazik. Emiatt a puffer 35 mp-re van állítva, és
-- MINDKÉT gomb ffmpeg-gel vágja pontos hosszúra a fájl VÉGÉBŐL.
-- suffix = "_15s" a rövid klippnek, "" a teljesnek (az visszakapja az eredeti
-- fájlnevet, hogy a lánc többi tagjának ne változzon semmi).
local function make_clip(source, seconds, suffix)
    local base, ext = path_without_extension(source)

    -- Elsőnek a FORRÁST nevezzük át, hogy (a) az OBS véletlenül se írhassa
    -- felül, ha ugyanabban a másodpercben újabb mentés történik, és (b) a
    -- teljes klipp ága fel tudja szabadítani magának az eredeti fájlnevet.
    local counter = 1
    local safe_source = base .. "_processing" .. ext
    while file_exists(safe_source) do
        safe_source = base .. "_processing_" .. tostring(counter) .. ext
        counter = counter + 1
    end

    local ren_ok, err = os.rename(source, safe_source)
    if ren_ok then
        source = safe_source
    else
        obs.script_log(obs.LOG_WARNING, "Could not rename source: " .. tostring(err))
    end

    local output = base .. suffix .. ext
    counter = 1
    while file_exists(output) do
        output = base .. suffix .. "_" .. tostring(counter) .. ext
        counter = counter + 1
    end

    local cmd = string.format(
        "ffmpeg -hide_banner -loglevel error -y -sseof -%d -i %s -c copy %s",
        seconds,
        shell_quote(source),
        shell_quote(output)
    )

    local ok = os.execute(cmd)
    if ok == true or ok == 0 then
        obs.script_log(obs.LOG_INFO, string.format("Created %ds replay clip: %s", seconds, output))
        play_notification_sound()
        local removed, remove_error = os.remove(source)
        if removed then
            obs.script_log(obs.LOG_INFO, "Removed temporary full replay: " .. source)
        else
            obs.script_log(obs.LOG_WARNING, "Could not remove temporary full replay: " .. tostring(remove_error))
        end
    else
        obs.script_log(obs.LOG_WARNING, string.format("Failed to create %ds replay clip from: %s", seconds, source))
    end
end

local function save_15s_replay(pressed)
    if not pressed then
        return
    end

    pending_15s_saves = pending_15s_saves + 1
    obs.script_log(obs.LOG_INFO, "15s replay save queued. Queue size: " .. tostring(pending_15s_saves))
    obs.obs_frontend_replay_buffer_save()
end

local function on_frontend_event(event)
    if event ~= obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_SAVED then
        return
    end

    local is_full_save = pending_15s_saves <= 0
    if not is_full_save then
        pending_15s_saves = pending_15s_saves - 1
    end

    local newest = latest_replay_file()
    if newest == nil then
        obs.script_log(obs.LOG_WARNING, "Could not find saved replay file in: " .. replay_dir)
        -- A visszajelzés akkor is járjon, ha a vágáshoz nem találtuk meg a fájlt
        play_notification_sound()
        return
    end

    if is_full_save then
        make_clip(newest, full_clip_seconds, "")
    else
        make_clip(newest, clip_seconds, "_15s")
    end
end

function script_description()
    return "A replay buffer 35 mp-et tárol, ez a szkript pontos hosszúra vágja a végét: a saját gyorsbillentyűje 15 mp-es klippet készít (_15s a névben), az OBS sima replay-mentése pedig pontosan 30 mp-eset, az eredeti fájlnéven."
end

function script_properties()
    local props = obs.obs_properties_create()
    obs.obs_properties_add_path(props, "replay_dir", "Replay folder", obs.OBS_PATH_DIRECTORY, nil, replay_dir)
    obs.obs_properties_add_int(props, "clip_seconds", "Clip seconds (rövid, PageDown)", 1, 120, 1)
    obs.obs_properties_add_int(props, "full_clip_seconds", "Clip seconds (teljes, PageUp)", 1, 120, 1)
    obs.obs_properties_add_text(props, "sound_device", "Ding hangeszköz (NEM az OBS által felvett sink)", obs.OBS_TEXT_DEFAULT)
    return props
end

function script_defaults(settings)
    obs.obs_data_set_default_string(settings, "replay_dir", replay_dir)
    obs.obs_data_set_default_int(settings, "clip_seconds", clip_seconds)
    obs.obs_data_set_default_int(settings, "full_clip_seconds", full_clip_seconds)
    obs.obs_data_set_default_string(settings, "sound_device", sound_device)
end

function script_update(settings)
    replay_dir = obs.obs_data_get_string(settings, "replay_dir")
    clip_seconds = obs.obs_data_get_int(settings, "clip_seconds")
    full_clip_seconds = obs.obs_data_get_int(settings, "full_clip_seconds")
    sound_device = obs.obs_data_get_string(settings, "sound_device")
end

function script_load(settings)
    hotkey_id = obs.obs_hotkey_register_frontend("save_15s_replay", "Save 15s Replay", save_15s_replay)
    local hotkey_save_array = obs.obs_data_get_array(settings, "save_15s_replay")
    if hotkey_save_array ~= nil then
        obs.obs_hotkey_load(hotkey_id, hotkey_save_array)
        obs.obs_data_array_release(hotkey_save_array)
    end

    obs.obs_frontend_add_event_callback(on_frontend_event)
end

function script_save(settings)
    local hotkey_save_array = obs.obs_hotkey_save(hotkey_id)
    obs.obs_data_set_array(settings, "save_15s_replay", hotkey_save_array)
    obs.obs_data_array_release(hotkey_save_array)
end
