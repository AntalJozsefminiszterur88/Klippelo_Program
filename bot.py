import asyncio
import audioop
import os
import random
import re
import tempfile
import threading
from dataclasses import dataclass, field
from typing import Dict, List, Optional

import discord
from discord.ext import commands, tasks

try:
    import yt_dlp as youtube_dl
except ImportError:  # pragma: no cover - optional dependency
    youtube_dl = None

try:
    import spotipy
    from spotipy.oauth2 import SpotifyClientCredentials
except ImportError:  # pragma: no cover - optional dependency
    spotipy = None

try:
    from gtts import gTTS
except ImportError:  # pragma: no cover - optional dependency
    gTTS = None


YTDL_OPTIONS = {
    "format": "bestaudio/best",
    "quiet": True,
    "default_search": "ytsearch",
    "source_address": "0.0.0.0",
    "noplaylist": True,
    "extract_flat": "in_playlist",
    "http_headers": {
        "User-Agent": "Mozilla/5.0 (Linux; Android 10) AppleWebKit/537.36"
    },
}

FFMPEG_OPTIONS = {
    "before_options": "-reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5",
    "options": "-vn",
}

SPOTIFY_TRACK_RE = re.compile(r"open\.spotify\.com/track/(?P<id>[a-zA-Z0-9]+)")


class MixingAudioSource(discord.AudioSource):
    def __init__(self, main_source: Optional[discord.AudioSource] = None) -> None:
        self.main_source = main_source
        self.sfx_sources: List[discord.AudioSource] = []
        self._lock = threading.Lock()

    def is_opus(self) -> bool:
        return False

    async def set_main_source(self, source: Optional[discord.AudioSource]) -> None:
        with self._lock:
            self.main_source = source

    async def add_sfx(self, source: discord.AudioSource) -> None:
        with self._lock:
            self.sfx_sources.append(source)

    def _read_source(self, source: discord.AudioSource) -> bytes:
        try:
            return source.read()
        except Exception:
            return b""

    def read(self) -> bytes:
        # Note: discord.py calls read in a non-async context.
        main_chunk = b""
        sfx_chunks: List[bytes] = []
        finished_sources: List[discord.AudioSource] = []

        with self._lock:
            if self.main_source:
                main_chunk = self._read_source(self.main_source)
                if not main_chunk:
                    self.main_source = None

            for source in list(self.sfx_sources):
                chunk = self._read_source(source)
                if chunk:
                    sfx_chunks.append(chunk)
                else:
                    finished_sources.append(source)

            if finished_sources:
                for source in finished_sources:
                    if source in self.sfx_sources:
                        self.sfx_sources.remove(source)

        if not main_chunk and not sfx_chunks:
            return b""

        chunks = [main_chunk] if main_chunk else []
        chunks.extend(sfx_chunks)
        max_len = max(len(chunk) for chunk in chunks)

        def pad(data: bytes) -> bytes:
            if len(data) < max_len:
                return data + b"\x00" * (max_len - len(data))
            return data

        if main_chunk:
            mixed = pad(main_chunk)
        else:
            mixed = b"\x00" * max_len

        for chunk in sfx_chunks:
            mixed = audioop.add(mixed, pad(chunk), 2)

        return mixed


class YTDLSource(discord.PCMVolumeTransformer):
    def __init__(self, source, *, data, volume=0.5):
        super().__init__(source, volume)
        self.data = data
        self.title = data.get("title")
        self.url = data.get("url")

    @classmethod
    async def from_url(cls, url: str, *, loop: asyncio.AbstractEventLoop):
        if youtube_dl is None:
            raise RuntimeError("yt_dlp is required for YouTube playback.")
        ytdl = youtube_dl.YoutubeDL(YTDL_OPTIONS)
        data = await loop.run_in_executor(None, lambda: ytdl.extract_info(url, download=False))
        if "entries" in data:
            data = data["entries"][0]
        filename = data["url"]
        return cls(discord.FFmpegPCMAudio(filename, **FFMPEG_OPTIONS), data=data)


class LocalFileSource(discord.PCMVolumeTransformer):
    def __init__(self, filepath: str, volume: float = 0.5):
        source = discord.FFmpegPCMAudio(filepath, **FFMPEG_OPTIONS)
        super().__init__(source, volume)
        self.filepath = filepath
        self.title = os.path.basename(filepath)


@dataclass
class AudioState:
    mixer: MixingAudioSource = field(default_factory=MixingAudioSource)
    voice_client: Optional[discord.VoiceClient] = None
    jimmy_mode: Optional[str] = None
    prank_task: Optional[asyncio.Task] = None


@dataclass
class RouletteGame:
    guild_id: int
    mode: int
    stake: str
    players: List[discord.Member]
    current_index: int = 0
    chamber_count: int = 0
    bullet_position: int = field(default_factory=lambda: random.randint(1, 6))
    active: bool = True
    voice_channel: Optional[discord.VoiceChannel] = None

    def next_player(self) -> discord.Member:
        player = self.players[self.current_index]
        self.current_index = (self.current_index + 1) % len(self.players)
        return player

    async def start(self, ctx: commands.Context) -> None:
        if ctx.author.voice and ctx.author.voice.channel:
            self.voice_channel = ctx.author.voice.channel
        if not self.voice_channel:
            await ctx.send("Unable to lock the channel: no voice channel detected.")
            return
        try:
            await self.voice_channel.set_permissions(
                ctx.guild.default_role,
                connect=False,
            )
        except discord.Forbidden:
            await ctx.send(
                "Warning: missing permission to lock the voice channel. Continuing without lock."
            )

    async def stop(self, ctx: commands.Context) -> None:
        if not self.voice_channel:
            return
        try:
            await self.voice_channel.set_permissions(
                ctx.guild.default_role,
                connect=None,
            )
        except discord.Forbidden:
            await ctx.send(
                "Warning: missing permission to unlock the voice channel. It may remain locked."
            )


intents = discord.Intents.default()
intents.message_content = True
intents.members = True

bot = commands.Bot(command_prefix="!", intents=intents)


audio_states: Dict[int, AudioState] = {}
roulette_games: Dict[int, RouletteGame] = {}


def get_audio_state(guild_id: int) -> AudioState:
    if guild_id not in audio_states:
        audio_states[guild_id] = AudioState()
    return audio_states[guild_id]


async def ensure_voice(ctx: commands.Context) -> Optional[discord.VoiceClient]:
    if not ctx.author.voice or not ctx.author.voice.channel:
        await ctx.send("You need to be in a voice channel.")
        return None
    state = get_audio_state(ctx.guild.id)
    channel = ctx.author.voice.channel
    if state.voice_client and state.voice_client.is_connected():
        if state.voice_client.channel != channel:
            await state.voice_client.move_to(channel)
    else:
        state.voice_client = await channel.connect()
    return state.voice_client


async def ensure_mixer_playing(ctx: commands.Context) -> Optional[MixingAudioSource]:
    voice = await ensure_voice(ctx)
    if not voice:
        return None
    state = get_audio_state(ctx.guild.id)
    if not voice.is_playing():
        voice.play(state.mixer)
    return state.mixer


def resolve_spotify_track(url: str) -> Optional[str]:
    if spotipy is None:
        return None
    match = SPOTIFY_TRACK_RE.search(url)
    if not match:
        return None
    client_id = os.getenv("SPOTIFY_CLIENT_ID")
    client_secret = os.getenv("SPOTIFY_CLIENT_SECRET")
    if not client_id or not client_secret:
        return None
    auth = SpotifyClientCredentials(client_id=client_id, client_secret=client_secret)
    client = spotipy.Spotify(auth_manager=auth)
    track = client.track(match.group("id"))
    artists = ", ".join(artist["name"] for artist in track["artists"])
    return f"{artists} - {track['name']}"


@bot.event
async def on_ready():
    quote_of_the_day.start()
    print(f"Logged in as {bot.user}")


@bot.command(name="play")
async def play(ctx: commands.Context, *, query: str):
    mixer = await ensure_mixer_playing(ctx)
    if not mixer:
        return
    loop = asyncio.get_event_loop()

    if query.startswith("spotify") or "open.spotify.com" in query:
        resolved = resolve_spotify_track(query)
        if resolved:
            query = resolved
        else:
            await ctx.send("Spotify support not configured. Provide a YouTube link or search term.")
            return

    if os.path.exists(query):
        source = LocalFileSource(query)
    else:
        source = await YTDLSource.from_url(query, loop=loop)

    await mixer.set_main_source(source)
    await ctx.send(f"Now playing: {source.title}")


@bot.command(name="stop")
async def stop(ctx: commands.Context):
    state = get_audio_state(ctx.guild.id)
    if state.voice_client:
        await state.mixer.set_main_source(None)
        state.voice_client.stop()
        await ctx.send("Playback stopped.")


@bot.command(name="pause")
async def pause(ctx: commands.Context):
    state = get_audio_state(ctx.guild.id)
    if state.voice_client and state.voice_client.is_playing():
        state.voice_client.pause()
        await ctx.send("Paused.")


@bot.command(name="resume")
async def resume(ctx: commands.Context):
    state = get_audio_state(ctx.guild.id)
    if state.voice_client and state.voice_client.is_paused():
        state.voice_client.resume()
        await ctx.send("Resumed.")


@bot.command(name="mondd")
async def tts_command(ctx: commands.Context, *, text: str):
    mixer = await ensure_mixer_playing(ctx)
    if not mixer:
        return
    if gTTS is None:
        await ctx.send("gTTS is not installed; TTS is unavailable.")
        return
    with tempfile.NamedTemporaryFile(delete=False, suffix=".mp3") as tmp:
        gTTS(text=text, lang="hu").save(tmp.name)
        await mixer.add_sfx(discord.FFmpegPCMAudio(tmp.name, **FFMPEG_OPTIONS))
    await ctx.send("TTS queued.")


@bot.command(name="Jimmy")
async def jimmy_mode(ctx: commands.Context, mode: Optional[str] = None):
    state = get_audio_state(ctx.guild.id)
    if mode is None:
        await ctx.send(f"Current Jimmy mode: {state.jimmy_mode or 'off'}")
        return
    if mode.lower() == "off":
        state.jimmy_mode = None
    else:
        state.jimmy_mode = mode.lower()
    await ctx.send(f"Jimmy mode set to: {state.jimmy_mode or 'off'}")


async def prank_loop(ctx: commands.Context, interval: int, filepath: str):
    mixer = await ensure_mixer_playing(ctx)
    if not mixer:
        return
    while True:
        await mixer.add_sfx(discord.FFmpegPCMAudio(filepath, **FFMPEG_OPTIONS))
        await asyncio.sleep(interval)


@bot.command(name="prankloop")
async def start_prank(ctx: commands.Context, interval: int, *, filepath: str):
    state = get_audio_state(ctx.guild.id)
    if state.prank_task and not state.prank_task.done():
        state.prank_task.cancel()
    state.prank_task = asyncio.create_task(prank_loop(ctx, interval, filepath))
    await ctx.send("Prank loop started.")


@bot.command(name="prankstop")
async def stop_prank(ctx: commands.Context):
    state = get_audio_state(ctx.guild.id)
    if state.prank_task and not state.prank_task.done():
        state.prank_task.cancel()
        await ctx.send("Prank loop stopped.")


@tasks.loop(hours=24)
async def quote_of_the_day():
    channel_id = os.getenv("QUOTE_CHANNEL_ID")
    if not channel_id:
        return
    channel = bot.get_channel(int(channel_id))
    if not channel:
        return
    try:
        import requests

        response = requests.get("https://api.quotable.io/random", timeout=10)
        response.raise_for_status()
        data = response.json()
        await channel.send(f"Quote of the day: {data['content']} — {data['author']}")
    except Exception:
        await channel.send("Quote of the day: Stay awesome!")


async def setup_roulette(ctx: commands.Context) -> Optional[RouletteGame]:
    mixer = await ensure_mixer_playing(ctx)
    if not mixer:
        return None
    intro_path = "/app/roulette_sounds/intro.mp3"
    if os.path.exists(intro_path):
        await mixer.set_main_source(discord.FFmpegPCMAudio(intro_path, **FFMPEG_OPTIONS))

    await ctx.send("Russian Roulette V2 setup. Mode? (1: spin each turn, 2: spin once)")

    def check_mode(msg: discord.Message) -> bool:
        return msg.author == ctx.author and msg.channel == ctx.channel and msg.content in {"1", "2"}

    try:
        mode_msg = await bot.wait_for("message", timeout=30, check=check_mode)
    except asyncio.TimeoutError:
        await ctx.send("Setup timed out.")
        return None

    await ctx.send("Stake? (kick / disconnect)")

    def check_stake(msg: discord.Message) -> bool:
        return msg.author == ctx.author and msg.channel == ctx.channel and msg.content.lower() in {
            "kick",
            "disconnect",
        }

    try:
        stake_msg = await bot.wait_for("message", timeout=30, check=check_stake)
    except asyncio.TimeoutError:
        await ctx.send("Setup timed out.")
        return None

    game = RouletteGame(
        guild_id=ctx.guild.id,
        mode=int(mode_msg.content),
        stake=stake_msg.content.lower(),
        players=[],
    )
    roulette_games[ctx.guild.id] = game
    return game


async def collect_players(ctx: commands.Context, game: RouletteGame) -> bool:
    join_message = await ctx.send("Type !énjövök to join! 60s remaining.")

    def check_join(msg: discord.Message) -> bool:
        return (
            msg.content.lower() == "!énjövök"
            and msg.guild == ctx.guild
            and msg.author.voice
            and msg.author.voice.channel == ctx.author.voice.channel
        )

    async def countdown():
        for remaining in range(60, 0, -5):
            await asyncio.sleep(5)
            await join_message.edit(content=f"Type !énjövök to join! {remaining}s remaining.")

    countdown_task = asyncio.create_task(countdown())
    end_time = asyncio.get_event_loop().time() + 60

    while asyncio.get_event_loop().time() < end_time:
        try:
            msg = await bot.wait_for("message", timeout=5, check=check_join)
        except asyncio.TimeoutError:
            continue
        if msg.author not in game.players:
            game.players.append(msg.author)
            await ctx.send(f"{msg.author.display_name} joined.")

    countdown_task.cancel()

    if len(game.players) < 2:
        await ctx.send("Not enough players to start.")
        return False

    return True


async def play_sfx(mixer: MixingAudioSource, filepath: str):
    if os.path.exists(filepath):
        await mixer.add_sfx(discord.FFmpegPCMAudio(filepath, **FFMPEG_OPTIONS))


async def handle_punishment(ctx: commands.Context, player: discord.Member, stake: str):
    if stake == "disconnect":
        try:
            await player.move_to(None)
            await ctx.send(f"{player.display_name} was disconnected.")
        except discord.Forbidden:
            await ctx.send("Missing permissions to disconnect the player.")
    else:
        try:
            await player.kick(reason="Russian Roulette")
            await ctx.send(f"{player.display_name} was kicked.")
        except discord.Forbidden:
            await ctx.send("Missing permissions to kick the player.")


async def play_round(ctx: commands.Context, game: RouletteGame):
    state = get_audio_state(ctx.guild.id)
    mixer = state.mixer
    cock_path = "/app/roulette_sounds/cock.mp3"
    click_path = "/app/roulette_sounds/click.mp3"
    bang_path = "/app/roulette_sounds/bang.mp3"

    while game.active:
        player = game.next_player()
        await ctx.send(f"{player.mention}, it's your turn.")
        await play_sfx(mixer, cock_path)
        await asyncio.sleep(random.uniform(1, 2))

        if game.mode == 1:
            hit = random.randint(1, 6) == 1
        else:
            game.chamber_count += 1
            hit = game.chamber_count == game.bullet_position

        if game.stake == "kick" and player.id == ctx.guild.owner_id:
            hit = False

        if hit:
            await play_sfx(mixer, bang_path)
            await handle_punishment(ctx, player, game.stake)
            game.active = False
            await mixer.set_main_source(None)
            if state.voice_client:
                state.voice_client.stop()
            await ctx.send("Game over.")
        else:
            await play_sfx(mixer, click_path)
            await ctx.send("Click. You're safe!")
            await asyncio.sleep(1)


@bot.command(name="rulett2")
async def roulette_v2(ctx: commands.Context):
    if ctx.guild.id in roulette_games and roulette_games[ctx.guild.id].active:
        await ctx.send("A roulette game is already running.")
        return

    game = await setup_roulette(ctx)
    if not game:
        return

    if not await collect_players(ctx, game):
        roulette_games.pop(ctx.guild.id, None)
        return

    await ctx.send("Game starting. Good luck!")
    await game.start(ctx)
    try:
        await play_round(ctx, game)
    finally:
        await game.stop(ctx)
        roulette_games.pop(ctx.guild.id, None)


if __name__ == "__main__":
    token = os.getenv("DISCORD_TOKEN")
    if not token:
        raise RuntimeError("DISCORD_TOKEN is required")
    bot.run(token)
