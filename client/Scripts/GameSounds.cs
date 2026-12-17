using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Sounds;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// Plays the game's own sound effects and ambiences, read from the install at run time. A sound
/// is named as the game names it ("cit-wood chop 1", "ve_citizen_s1", "amb-country"): its
/// definition is <c>sounds/&lt;name&gt;.sdf</c> and the wave it points at is in <c>sounds/high</c>.
/// Nothing here affects the match; it only listens to what the view reports.
/// </summary>
public partial class GameSounds : Node
{
    private const int Voices = 16;
    private const float FadePerSecond = 0.6f;

    /// <summary>
    /// How fast a sound with a place follows the camera, as a share of its full loudness each
    /// second: moving away fades it out over about a third of a second instead of cutting it.
    /// </summary>
    private const float FollowPerSecond = 3f;

    /// <summary>Quieter than this a sound is not started at all, and one that fades below it stops (saves voices on big maps).</summary>
    private const float Audible = 0.02f;

    private readonly Dictionary<string, (SoundDefinition Definition, AudioStream? Stream)?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AudioStreamPlayer> _players = new();

    // For each voice: where its sound comes from (null for one heard everywhere, such as a
    // button click), its loudness before distance, and the loudness it is played at now.
    private readonly List<Vector2?> _places = new();
    private readonly List<float> _baseVolumes = new();
    private readonly List<float> _levels = new();
    private readonly Random _random = new();
    private GameFileSystem? _fileSystem;
    private AudioStreamPlayer? _ambient;
    private AudioStreamPlayer? _ambientOld;
    private string _ambientName = string.Empty;
    private float _ambientVolume;
    private Dictionary<string, float>? _ambientLevels;

    /// <summary>How many sounds were started since the files were mounted; shown by automated runs.</summary>
    public int Played { get; private set; }

    /// <summary>Name of the ambience that is playing, or empty.</summary>
    public string Ambient => _ambientName;

    /// <summary>False silences everything, for automated runs.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// How well the camera hears a place on the map (1 in the middle of the view, 0 out of
    /// earshot). Sounds given a place are made louder or quieter by it as the camera moves.
    /// </summary>
    public Func<Vector2, float>? Hearing { get; set; }

    /// <summary>Uses the files of this install from now on.</summary>
    public void Mount(GameFileSystem? fileSystem)
    {
        _fileSystem = fileSystem;
        _cache.Clear();
        _ambientLevels = null;
        _tableSounds = null;
        Played = 0;
        StopAll();
    }

    /// <summary>
    /// The unit names that have voice lines for a nation's voice letters ("ve" gives "citizen",
    /// "longbow", "priest" ...), read once from the sound files' names.
    /// </summary>
    public IReadOnlyList<string> VoiceStems(string voice)
    {
        _voiceStems ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (_voiceStems.TryGetValue(voice, out List<string>? known))
        {
            return known;
        }

        var stems = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_fileSystem is not null)
        {
            string start = $"sounds/{voice}_";
            foreach (GameFile file in _fileSystem.Files)
            {
                string path = file.Path;
                if (!path.StartsWith(start, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".sdf", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string rest = path[start.Length..^4];
                int cut = rest.LastIndexOf('_');
                if (cut > 0)
                {
                    stems.Add(rest[..cut].ToLowerInvariant());
                }
            }
        }

        known = new List<string>(stems);
        _voiceStems[voice] = known;
        return known;
    }

    private Dictionary<string, List<string>>? _voiceStems;

    /// <summary>True when the install has a sound of this name.</summary>
    public bool Has(string name) => Find(name) is not null;

    /// <summary>The voice the last sound went to; null when it was not heard (sound off or too quiet).</summary>
    public AudioStreamPlayer? LastVoice { get; private set; }

    /// <summary>
    /// Plays a sound once. <paramref name="gain"/> scales the loudness the game gives it, for
    /// example for distance. Returns false when the install has no such sound.
    /// </summary>

    /// <summary>True when every sound played is printed (the --sound-log check).</summary>
    public bool LogPlays { get; set; }

    public bool Play(string name, float gain = 1f, Vector2? at = null)
    {
        (SoundDefinition Definition, AudioStream? Stream)? sound = Find(name);
        if (sound is null || sound.Value.Stream is null)
        {
            return false;
        }

        Played++;
        if (LogPlays)
        {
            GD.Print($"Sound: {name}");
        }

        LastVoice = null;
        float volume = sound.Value.Definition.Volume * gain;
        float heard = at is { } place && Hearing is { } hearing ? hearing(place) : 1f;
        if (!Enabled || volume * heard <= (at is null ? 0.003f : Audible))
        {
            return true;
        }

        PlayStream(sound.Value.Stream, volume, at, heard);
        return true;
    }

    private readonly Dictionary<string, AudioStream?> _waves = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Plays a wave file of the install by its own name (the game's announcements, such as
    /// "e_civadvanced.wav", have no sound definition of their own). False when there is none.
    /// </summary>
    public bool PlayWave(string fileName, float gain = 1f)
    {
        if (!_waves.TryGetValue(fileName, out AudioStream? stream))
        {
            stream = LoadStream(fileName, loop: false);
            _waves[fileName] = stream;
        }

        if (stream is null)
        {
            return false;
        }

        Played++;
        if (LogPlays)
        {
            GD.Print($"Sound: {fileName}");
        }

        LastVoice = null;
        if (Enabled && gain > 0.003f)
        {
            PlayStream(stream, gain);
        }

        return true;
    }

    private void PlayStream(AudioStream stream, float volume, Vector2? at = null, float heard = 1f)
    {
        float level = Math.Clamp(volume * heard, 0f, 1f);
        int voice = _players.FindIndex(candidate => !candidate.Playing);
        if (voice < 0 && _players.Count < Voices)
        {
            var created = new AudioStreamPlayer { Bus = GameSettings.SoundBus };
            AddChild(created);
            _players.Add(created);
            _places.Add(null);
            _baseVolumes.Add(0f);
            _levels.Add(0f);
            voice = _players.Count - 1;
        }

        if (voice < 0)
        {
            // Every voice is busy (a big battle on a 20-player map): the quietest sound gives way,
            // but only to a louder one, so far-off noise never cuts off what is near the camera.
            int quietest = 0;
            for (int i = 1; i < _players.Count; i++)
            {
                if (_levels[i] < _levels[quietest])
                {
                    quietest = i;
                }
            }

            if (_levels[quietest] >= level)
            {
                return;
            }

            voice = quietest;
        }

        AudioStreamPlayer player = _players[voice];
        _places[voice] = at;
        _baseVolumes[voice] = Math.Clamp(volume, 0f, 1f);
        _levels[voice] = level;
        player.Stream = stream;
        player.VolumeDb = Mathf.LinearToDb(Math.Max(level, 0.0001f));
        player.Play();
        LastVoice = player;
    }

    /// <summary>Makes each sound that has a place follow the camera: louder as it comes near, fading out as it leaves earshot.</summary>
    private void FollowCamera(float delta)
    {
        if (Hearing is not { } hearing)
        {
            return;
        }

        float step = FollowPerSecond * delta;
        for (int i = 0; i < _players.Count; i++)
        {
            AudioStreamPlayer player = _players[i];
            if (!player.Playing || _places[i] is not { } place)
            {
                continue;
            }

            float target = _baseVolumes[i] * hearing(place);
            float level = _levels[i];
            level = level < target ? Math.Min(target, level + (step * _baseVolumes[i])) : Math.Max(target, level - (step * _baseVolumes[i]));
            _levels[i] = level;
            if (level <= Audible * 0.5f && target <= Audible * 0.5f)
            {
                player.Stop();
                continue;
            }

            player.VolumeDb = Mathf.LinearToDb(Math.Max(level, 0.0001f));
        }
    }

    /// <summary>Plays one of these sounds, like <see cref="PlayAny"/>; returns how long it lasts in seconds, 0 when none was played.</summary>
    public double PlayAnyTimed(IReadOnlyList<string> names, float gain = 1f, Vector2? at = null)
    {
        if (names.Count == 0)
        {
            return 0;
        }

        int start = _random.Next(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[(start + i) % names.Count];
            if (Find(name) is { Stream: { } stream } && Play(name, gain, at))
            {
                return Math.Max(0.2, stream.GetLength());
            }
        }

        return 0;
    }

    /// <summary>Plays the first of these sounds that the install has, picked at random among equals.</summary>
    public bool PlayAny(IReadOnlyList<string> names, float gain = 1f, Vector2? at = null)
    {
        if (names.Count == 0)
        {
            return false;
        }

        int start = _random.Next(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            if (Play(names[(start + i) % names.Count], gain, at))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Makes this the repeating background sound, fading from the one before. An empty name
    /// fades to silence.
    /// </summary>
    public void SetAmbient(string name, string tableEntry = "")
    {
        if (string.Equals(name, _ambientName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        (SoundDefinition Definition, AudioStream? Stream)? sound = name.Length > 0 ? Find(name) : null;
        if (name.Length > 0 && (sound is null || sound.Value.Stream is null))
        {
            return;
        }

        _ambientName = name;
        _ambientOld?.Stop();
        (_ambientOld, _ambient) = (_ambient, _ambientOld);
        if (sound is null)
        {
            return;
        }

        if (_ambient is null)
        {
            _ambient = new AudioStreamPlayer { Bus = GameSettings.AmbientBus };
            AddChild(_ambient);
        }

        _ambientVolume = sound.Value.Definition.Volume * AmbientLevel(tableEntry) * AmbientTrim;
        _ambient.Stream = Looping(sound.Value.Stream!);
        _ambient.VolumeDb = -60f;
        if (Enabled)
        {
            _ambient.Play();
        }
    }

    /// <summary>
    /// How loud the game plays an ambience: the first number after the ids in its record of
    /// <c>db/dbambientsounds.dat</c> (0.2 for "Day Town", 0.3 for "Forest"). Ambiences are a
    /// quiet bed under the other sounds; 0.3 when the table has no such entry.
    /// </summary>
    /// <summary>Extra quietening of ambiences, by ear: Devin asked twice for the nature sounds to be quieter than the table's level alone.</summary>
    private const float AmbientTrim = 0.15f;

    private float AmbientLevel(string tableEntry)
    {
        const int RecordSize = 152;
        if (_ambientLevels is null)
        {
            _ambientLevels = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbambientsounds.dat", out GameFile? file))
            {
                byte[] data = _fileSystem.ReadAllBytes(file);
                for (int offset = 4; offset + RecordSize <= data.Length; offset += RecordSize)
                {
                    int length = Array.IndexOf(data, (byte)0, offset, 100) - offset;
                    if (length > 0)
                    {
                        string entry = System.Text.Encoding.Latin1.GetString(data, offset, length);
                        _ambientLevels[entry] = Math.Clamp(BitConverter.ToSingle(data, offset + 112), 0f, 1f);
                    }
                }
            }
        }

        return _ambientLevels.TryGetValue(tableEntry, out float level) ? level : 0.3f;
    }

    private Dictionary<int, string>? _tableSounds;

    /// <summary>
    /// Plays a sound by its number in the game's sound table (<c>db/dbsounds.dat</c>), which is
    /// how the game's menus name the click of each button. False when the table has no such sound.
    /// </summary>
    public bool PlayTableSound(int index, float gain = 1f)
    {
        if (index < 0)
        {
            return false;
        }

        if (_tableSounds is null)
        {
            _tableSounds = new Dictionary<int, string>();
            if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbsounds.dat", out GameFile? file))
            {
                // A count, then per sound: a counted wave path, a name of 100 bytes, the sound
                // definition's name of 100 bytes, and eight numbers of which the second is the index.
                byte[] data = _fileSystem.ReadAllBytes(file);
                int position = 4;
                while (position + 4 <= data.Length)
                {
                    int length = BitConverter.ToInt32(data, position);
                    position += 4;
                    if (length < 0 || position + length + 232 > data.Length)
                    {
                        break;
                    }

                    position += length;
                    int end = Array.IndexOf(data, (byte)0, position + 100, 100);
                    string definition = System.Text.Encoding.Latin1.GetString(data, position + 100, (end < 0 ? position + 200 : end) - (position + 100));
                    int number = BitConverter.ToInt32(data, position + 204);
                    if (definition.Length > 0 && number >= 0)
                    {
                        _tableSounds[number] = definition;
                    }

                    position += 232;
                }
            }
        }

        return _tableSounds.TryGetValue(index, out string? name) && Play(name, gain);
    }

    /// <summary>Stops every sound and the ambience.</summary>
    public void StopAll()
    {
        foreach (AudioStreamPlayer player in _players)
        {
            player.Stop();
        }

        _ambient?.Stop();
        _ambientOld?.Stop();
        _ambientName = string.Empty;
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        FollowCamera((float)delta);
        float step = (float)delta * FadePerSecond;
        if (_ambient is not null && _ambient.Playing && _ambientName.Length > 0)
        {
            float now = Mathf.DbToLinear(_ambient.VolumeDb);
            _ambient.VolumeDb = Mathf.LinearToDb(Math.Max(0.001f, Math.Min(_ambientVolume, now + (step * _ambientVolume))));
        }

        if (_ambientOld is not null && _ambientOld.Playing)
        {
            float now = Mathf.DbToLinear(_ambientOld.VolumeDb) - step;
            if (now <= 0.002f)
            {
                _ambientOld.Stop();
            }
            else
            {
                _ambientOld.VolumeDb = Mathf.LinearToDb(now);
            }
        }
    }

    private (SoundDefinition Definition, AudioStream? Stream)? Find(string name)
    {
        if (_cache.TryGetValue(name, out (SoundDefinition Definition, AudioStream? Stream)? known))
        {
            return known;
        }

        (SoundDefinition Definition, AudioStream? Stream)? found = null;
        if (_fileSystem is not null && _fileSystem.TryGetFile($"sounds/{name}.sdf", out GameFile? file))
        {
            try
            {
                SoundDefinition definition = SoundDefinition.Read(_fileSystem.ReadAllBytes(file));
                // Every sound here is played once and left to end: a sound the game marks as looping
                // (fire, a weapon's rattle) would otherwise never stop. Ambience loops on its own player.
                AudioStream? stream = definition.Files.Count > 0 ? LoadStream(definition.Files[0], loop: false) : null;
                found = (definition, stream);
            }
            catch (Exception exception) when (exception is System.IO.InvalidDataException or System.IO.IOException)
            {
                GD.PrintErr($"Sound '{name}' could not be read: {exception.Message}");
            }
        }

        _cache[name] = found;
        return found;
    }

    private AudioStream? LoadStream(string fileName, bool loop)
    {
        if (_fileSystem is null)
        {
            return null;
        }

        foreach (string folder in new[] { "sounds/high/", "sounds/low/", "sounds/" })
        {
            if (!_fileSystem.TryGetFile(folder + fileName, out GameFile? file))
            {
                continue;
            }

            byte[] data = _fileSystem.ReadAllBytes(file);
            if (fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                return new AudioStreamMP3 { Data = data, Loop = loop };
            }

            if (!WaveFile.TryRead(data, out WaveFile? wave) || wave is null)
            {
                GD.PrintErr($"Sound file '{fileName}' is not a plain wave; skipped.");
                return null;
            }

            byte[] samples = wave.Samples;
            if (wave.BitsPerSample == 8)
            {
                // Wave files hold 8-bit samples unsigned; Godot wants them signed.
                samples = new byte[wave.Samples.Length];
                for (int i = 0; i < samples.Length; i++)
                {
                    samples[i] = (byte)(wave.Samples[i] - 128);
                }
            }

            int frames = samples.Length / (wave.Channels * wave.BitsPerSample / 8);
            return new AudioStreamWav
            {
                Format = wave.BitsPerSample == 8 ? AudioStreamWav.FormatEnum.Format8Bits : AudioStreamWav.FormatEnum.Format16Bits,
                MixRate = wave.SampleRate,
                Stereo = wave.Channels == 2,
                Data = samples,
                LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
                LoopBegin = 0,
                LoopEnd = frames,
            };
        }

        return null;
    }

    /// <summary>An ambience repeats even when its definition does not say so.</summary>
    private static AudioStream Looping(AudioStream stream)
    {
        if (stream is AudioStreamWav wave && wave.LoopMode == AudioStreamWav.LoopModeEnum.Disabled)
        {
            var copy = (AudioStreamWav)wave.Duplicate();
            copy.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
            copy.LoopBegin = 0;
            copy.LoopEnd = wave.Data.Length / ((wave.Stereo ? 2 : 1) * (wave.Format == AudioStreamWav.FormatEnum.Format8Bits ? 1 : 2));
            return copy;
        }

        if (stream is AudioStreamMP3 mp3 && !mp3.Loop)
        {
            return new AudioStreamMP3 { Data = mp3.Data, Loop = true };
        }

        return stream;
    }
}
