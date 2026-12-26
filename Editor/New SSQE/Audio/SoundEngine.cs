using New_SSQE.Preferences;
using New_SSQE.Services;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Backends.MiniAudio.Devices;
using SoundFlow.Backends.MiniAudio.Enums;
using SoundFlow.Codecs.FFMpeg;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Providers;
using SoundFlow.Structs;
using SoundFlow.Utils;
using Player = SoundFlow.Components.SoundPlayer;

namespace New_SSQE.Audio
{
    /// <summary>
    /// "Sound" in <see cref="InitializeSound(string)"/> and <see cref="PlaySound(string, float)"/> refers to a short audio clip to be played many times, possibly overlapping.
    /// These do not support tempo changes.
    /// <para></para>
    /// "Music" in <see cref="InitializeMusic(string, out string)"/> and <see cref="EncodeMusic(Player, string)"/> refers to a long audio file that will be loaded once and not need to play over itself.
    /// These support tempo changes and use <see cref="TempoProvider"/> as their <see cref="ISoundDataProvider"/> in each initialized <see cref="Player"/>.
    /// </summary>
    internal class SoundEngine
    {
        /// <summary>
        /// Initial queue size for sounds initialized with <see cref="InitializeSound(string)"/>
        /// <para></para>
        /// More copies of these sounds will be cached as needed
        /// </summary>
        private const int INITIAL_CACHE_SIZE = 8;
        /// <summary>
        /// Global volume multiplier for sounds
        /// </summary>
        public const float VOLUME_MULT = 2;
        /// <summary>
        /// Sample rate that all loaded sounds will be resampled to
        /// </summary>
        public const int SAMPLE_RATE = 44100;
        /// <summary>
        /// How often samples are read from the currently playing sound(s)
        /// <para></para>
        /// Time update frequency is 1 / PERIOD_MILLISECONDS Hz
        /// </summary>
        public const int PERIOD_MILLISECONDS = 4;

        /// <summary>
        /// Silence the MP3 encoder adds before the music, in samples per channel
        /// </summary>
        private const int MP3_ENCODER_DELAY = 1105;

        private static readonly AudioFormat format = new()
        {
            SampleRate = SAMPLE_RATE,
            Channels = 2,
            Format = SampleFormat.F32
        };

        private static readonly FFmpegCodecFactory ffmpegFactory = new();

        /// <summary>
        /// All supported file extensions in this engine, including periods
        /// </summary>
        public static IReadOnlyCollection<string> SupportedExtensions => [.. ffmpegFactory.SupportedFormatIds.Concat(["egg", "asset"]).Select((e) => "." + e)];
        /// <summary>
        /// All supported file extensions in this engine, formatted as *.abc;*.def;...;*.xyz
        /// </summary>
        public static string SupportedExtensionsString => string.Join(';', SupportedExtensions.Select((e) => "*" + e));

        private static readonly MiniAudioEngine engine;
        private static readonly AudioPlaybackDevice device;

        private static readonly Dictionary<string, Queue<Player>> cache = [];
        private static readonly Dictionary<string, ISoundDataProvider> providers = [];

        private static bool _mono = false;
        
        static SoundEngine()
        {
            engine = new();
            engine.RegisterCodecFactory(ffmpegFactory);
            engine.UpdateAudioDevicesInfo();

            device = engine.InitializePlaybackDevice(null, format, new MiniAudioDeviceConfig()
            {
                Wasapi = new() { Usage = WasapiUsage.ProAudio },
                PeriodSizeInMilliseconds = PERIOD_MILLISECONDS
            });
            device.Start();
        }

        private static float[] GetResampledData(string filename, bool mono, out string fileType)
        {
            try
            {
                return Decode(filename, mono, true, out fileType);
            }
            catch (Exception ex)
            {
                Logging.Log($"FFmpeg failed to decode audio, trying other codecs - {filename}", LogSeverity.WARN, ex);
                return Decode(filename, mono, false, out fileType);
            }
        }

        private static float[] Decode(string filename, bool mono, bool preferFFmpeg, out string fileType)
        {
            engine.SetCodecPriority(ffmpegFactory.FactoryId, preferFFmpeg ? 100 : -1);

            byte[] bytes = File.ReadAllBytes(filename);
            using MemoryStream stream = new(bytes);

            // StreamDataProvider returns garbage for some formats, such as M4A and FLAC
            using AssetDataProvider provider = new(engine, stream);
            fileType = $"{provider.FormatInfo?.FormatName}/{provider.FormatInfo?.CodecName}".ToLower();

            List<float> parsed = new(provider.Length);
            float[] buffer = new float[provider.SampleRate];

            int samples = 0;

            while ((samples = provider.ReadBytes(buffer)) > 0)
            {
                if (samples < buffer.Length)
                {
                    float[] sizedBuffer = new float[samples];
                    Array.Copy(buffer, sizedBuffer, samples);
                    parsed.AddRange(sizedBuffer);
                }
                else
                    parsed.AddRange(buffer);
            }

            float[] data = [.. parsed];
            parsed = [];

            if ((provider.FormatInfo?.ChannelCount ?? 2) == 1)
            {
                float[] stereoData = new float[data.Length * 2];

                for (int i = 0; i < data.Length; i++)
                {
                    stereoData[i * 2 + 0] = data[i];
                    stereoData[i * 2 + 1] = data[i];
                }

                data = stereoData;
            }

            float[] resampled = MathHelper.ResampleLinear(data, provider.FormatInfo?.ChannelCount ?? 2, provider.SampleRate, format.SampleRate);
            data = [];

            if (mono)
            {
                for (int i = 0; i < resampled.Length; i += 2)
                {
                    float left = resampled[i];
                    float right = resampled[i + 1];
                    float mid = (left + right) / 2;

                    resampled[i] = mid;
                    resampled[i + 1] = mid;
                }
            }
            
            for (int i = 0; i < resampled.Length; i++)
            {
                if (float.IsNaN(resampled[i]))
                    throw new InvalidDataException("Corrupted sample data");
            }

            return resampled;
        }

        private static void EnqueueNewSound(string filename)
        {
            if (!providers.TryGetValue(filename, out ISoundDataProvider? provider))
                provider = new RawDataProvider(GetResampledData(filename, _mono, out _));

            Queue<Player> queue = cache[filename];
            Player player = new(engine, format, provider);
            device.MasterMixer.AddComponent(player);

            player.PlaybackEnded += (s, e) =>
            {
                player.Stop();
                queue.Enqueue(player);
            };

            queue.Enqueue(player);
        }

        /// <summary>
        /// Prepare an initial queue for a sound at <paramref name="filename"/>
        /// </summary>
        /// <param name="filename">The file to initialize as a repeatable sound</param>
        public static void InitializeSound(string filename)
        {
            if (!cache.TryAdd(filename, []))
                cache[filename] = [];

            for (int i = 0; i < INITIAL_CACHE_SIZE; i++)
                EnqueueNewSound(filename);
        }

        /// <summary>
        /// Play the sound at <paramref name="filename"/>, initializing it if necessary
        /// </summary>
        /// <param name="filename">The file the sound is at, equivalent to </param>
        /// <param name="volume">The volume to play this sound at</param>
        public static void PlaySound(string filename, float volume = 1)
        {
            volume *= VOLUME_MULT;

            if (!cache.TryGetValue(filename, out Queue<Player>? queue))
            {
                InitializeSound(filename);
                queue = cache[filename];
            }

            try
            {
                if (queue.Count == 0)
                    EnqueueNewSound(filename);

                Player player = queue.Dequeue();
                player.Mute = Settings.muteSfx.Value;
                if (player.Volume != volume)
                    player.Volume = volume;
                player.Play();
            }
            catch { }
        }

        /// <summary>
        /// Load a music file from <paramref name="filename"/> and return its <see cref="Player"/>
        /// </summary>
        /// <param name="filename">The file to load music from</param>
        /// <param name="fileType">The audio format and codec associated with this file, not the same as the file extension!</param>
        /// <returns>A <see cref="Player"/> containing the loaded music with a <see cref="TempoProvider"/> as its <see cref="ISoundDataProvider"/></returns>
        public static Player InitializeMusic(string filename, out string fileType)
        {
            TempoProvider provider = new(GetResampledData(filename, _mono, out fileType), format);
            Player player = new(engine, format, provider);

            device.MasterMixer.AddComponent(player);
            return player;
        }

        /// <summary>
        /// Dispose a <see cref="Player"/> and its provider, removing it from the active playback device
        /// </summary>
        /// <param name="player">The <see cref="Player"/> to dispose of</param>
        public static void DisposePlayer(Player player)
        {
            device.MasterMixer.RemoveComponent(player);

            player.DataProvider.Dispose();
            player.Dispose();
        }

        /// <summary>
        /// Whether sounds should play in Mono (single-channel)
        /// </summary>
        public static bool IsMono => _mono;

        /// <summary>
        /// Sets whether sounds should play in Mono (single-channel)
        /// <para></para>
        /// Note that this will re-initialize all loaded sounds, and it WILL NOT re-initialize music!
        /// </summary>
        /// <param name="mono">Whether sounds should play in Mono</param>
        public static void SetMono(bool mono)
        {
            if (mono == _mono)
                return;
            _mono = mono;

            string[] sounds = [.. cache.Keys];

            foreach (Queue<Player> queue in cache.Values)
            {
                foreach (Player player in queue)
                    DisposePlayer(player);
            }
            cache.Clear();

            foreach (string sound in sounds)
                InitializeSound(sound);
        }

        /// <summary>
        /// Encode <paramref name="player"/> as an MP3 file to <paramref name="filename"/>
        /// </summary>
        /// <param name="player">The <see cref="Player"/> to encode to an MP3</param>
        /// <param name="filename">The destination file for the encoded MP3</param>
        /// <returns>Whether encoding succeeded</returns>
        public static bool EncodeMusic(Player player, string filename)
        {
            return player.DataProvider is TempoProvider provider && EncodeMusic(provider, filename);
        }

        /// <summary>
        /// Encode the music at <paramref name="source"/> as an MP3 file to <paramref name="filename"/>, unless it's already in a format that games can play
        /// </summary>
        /// <param name="source">The file to load music from</param>
        /// <param name="filename">The destination file for the encoded MP3</param>
        /// <param name="started">Called before converting, only if the music has to be converted</param>
        /// <returns>Whether an MP3 was written</returns>
        public static bool EncodeIfNeeded(string source, string filename, Action started)
        {
            // Never mixed down to mono, as that would become permanent
            float[] data = GetResampledData(source, false, out string fileType);
            if (fileType.StartsWith("mp3") || fileType == "ogg/vorbis")
                return false;

            started();
            return EncodeMusic(new TempoProvider(data, format), filename);
        }

        private static bool EncodeMusic(TempoProvider provider, string filename)
        {
            try
            {
                using Stream stream = File.Create(filename);
                ISoundEncoder? encoder = ffmpegFactory.CreateEncoder(stream, "mp3", format);
                if (encoder == null)
                    return false;

                // Skipped so the converted music stays in sync with the original
                provider.Seek(MP3_ENCODER_DELAY * format.Channels);

                float[] buffer = new float[SAMPLE_RATE];
                int samples = 0;

                while ((samples = provider.ReadBytesRaw(buffer)) > 0)
                {
                    float[] data = buffer;

                    if (samples < buffer.Length)
                    {
                        data = new float[samples];
                        Array.Copy(buffer, data, samples);
                    }

                    encoder.Encode(data);
                }

                encoder.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                Logging.Log("MP3 encoding failed", LogSeverity.ERROR, ex);
            }

            return false;
        }

        /// <summary>
        /// Safely dispose resources for this engine and its playback device
        /// </summary>
        public static void Dispose()
        {
            device.Stop();
            device.Dispose();
            engine.Dispose();
        }
    }
}
