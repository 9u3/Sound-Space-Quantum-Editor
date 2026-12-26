using New_SSQE.Misc;
using New_SSQE.NewGUI;
using New_SSQE.NewGUI.Dialogs;
using New_SSQE.NewGUI.Windows;
using New_SSQE.NewMaps;
using New_SSQE.Preferences;
using New_SSQE.Services;
using SoundFlow.Enums;
using Player = SoundFlow.Components.SoundPlayer;

namespace New_SSQE.Audio
{
    internal class MusicPlayer
    {
        private static Player? lastPlayer;
        private static TempoProvider? tempoProvider;

        /// <summary>
        /// Global music offset for <see cref="CurrentTime"/>
        /// </summary>
        public static float MusicOffset => Settings.musicOffset.Value - 28;

        /// <summary>
        /// Loads music from <paramref name="file"/> if possible, disposing previously loaded music and resetting the current time to 0
        /// </summary>
        /// <param name="file">The file to load music from</param>
        /// <returns>Whether file loading succeeded</returns>
        public static bool Load(string file)
        {
            if (!File.Exists(file))
                return false;

            if (lastPlayer != null)
                SoundEngine.DisposePlayer(lastPlayer);
            SoundEngine.SetMono(Settings.monoAudio.Value);

            try
            {
                Player player = SoundEngine.InitializeMusic(file, out string fileType);
                player.PlaybackEnded += (s, e) => OnEnded();
                lastPlayer = player;
                tempoProvider = player.DataProvider as TempoProvider;

                IsMP3 = fileType.StartsWith("mp3");
                IsOGG = fileType.StartsWith("ogg");

                if (tempoProvider != null)
                {
                    Waveform.Load(tempoProvider);
                    Spectrogram.Load(tempoProvider);
                }
                else
                {
                    Waveform.Reset();
                    Spectrogram.Reset();
                }

                Volume = Settings.masterVolume.Value.Value;
            }
            catch (Exception ex)
            {
                Logging.Log($"Audio failed to load - {file}", LogSeverity.ERROR, ex);
                MessageDialog.Show($"Audio failed to load [{Path.GetFileName(file)}]\n\n{ex.Message}", MBoxIcon.Warning, MBoxButtons.OK);
                return false;
            }

            Stop();

            return true;
        }

        /// <summary>
        /// Copies <paramref name="file"/> into the audio cache for <paramref name="id"/>, converting it to MP3 first if games can't play its format
        /// </summary>
        /// <param name="file">The file to import music from</param>
        /// <param name="id">The sound ID to import the music as</param>
        public static void Import(string file, string id)
        {
            string asset = Assets.CachedAt($"{id}.asset");
            string encoding = Assets.TempAt("tempimport.mp3");
            MessageDialog? progress = null;

            try
            {
                bool converted = SoundEngine.EncodeIfNeeded(file, encoding, () =>
                {
                    progress = MessageDialog.Show("Converting audio to MP3...\n\nThis can take a while for long songs.", MBoxIcon.Info, MBoxButtons.OK);
                    // Drawn now, as nothing else is drawn until the conversion is done
                    MainWindow.Instance.ForceRender();
                });

                if (progress != null)
                    Windowing.Close(progress);

                if (converted)
                {
                    File.Move(encoding, asset, true);
                    Logging.Log($"Converted imported audio to MP3 - {file}");
                    return;
                }

                if (progress != null)
                    MessageDialog.Show($"Failed to convert audio to MP3 [{Path.GetFileName(file)}]\n\nIt may still work in the editor, but not in games.", MBoxIcon.Warning, MBoxButtons.OK);
            }
            catch (Exception ex)
            {
                // Loading the copied file reports what's wrong with it
                Logging.Log($"Failed to read imported audio - {file}", LogSeverity.WARN, ex);
            }

            if (file != asset)
                File.Copy(file, asset, true);
        }

        /// <summary>
        /// Attempts to convert the currently loaded music to an MP3 file at the same location, replacing the old file
        /// </summary>
        public static void ConvertToMP3()
        {
            if (lastPlayer == null)
                return;

            string message = IsMP3
                ? "This audio is already an MP3 file! Do you want to convert it anyway?\nThis will take a while!"
                : "Are you sure you want to convert this audio to MP3?\nThis will take a while!";

            MessageDialog.Show(message, MBoxIcon.Info, MBoxButtons.Yes_No, (result) =>
            {
                if (result != DialogResult.Yes)
                    return;

                if (IsPlaying)
                    Pause();

                string toEncode = Assets.CachedAt($"{Mapping.Current.SoundID}.asset");
                string encoding = Assets.TempAt("tempaudio.mp3");

                try
                {
                    if (SoundEngine.EncodeMusic(lastPlayer, encoding))
                    {
                        File.Move(encoding, toEncode, true);
                        if (Load(toEncode))
                            GuiWindowEditor.ShowInfo("SUCCESSFULLY CONVERTED");
                    }
                    else
                        GuiWindowEditor.ShowWarn("FAILED TO CONVERT");
                }
                catch (Exception ex)
                {
                    Logging.Log("MP3 conversion failed", LogSeverity.ERROR, ex);
                    GuiWindowEditor.ShowWarn("FAILED TO CONVERT");
                }
            });
        }

        private static void OnEnded()
        {
            Pause();
            CurrentTime = TotalTime;
            Settings.currentTime.Value.Value = (float)(CurrentTime.TotalMilliseconds - MusicOffset);
        }

        /// <summary>
        /// Resume playback of the active player
        /// </summary>
        public static void Play()
        {
            CurrentTime = TimeSpan.FromMilliseconds(Settings.currentTime.Value.Value);
            lastPlayer?.Play();
        }

        /// <summary>
        /// Pause playback of the active player
        /// </summary>
        public static void Pause()
        {
            Settings.currentTime.Value.Value = (float)CurrentTime.TotalMilliseconds;
            lastPlayer?.Stop();
        }

        /// <summary>
        /// Gets or sets the active player's tempo / playback speed
        /// </summary>
        public static float Tempo
        {
            set
            {
                if (tempoProvider != null)
                    tempoProvider.Tempo = value;
            }
            get => tempoProvider?.Tempo ?? 1;
        }

        /// <summary>
        /// Gets or sets the active player's volume
        /// </summary>
        public static float Volume
        {
            set
            {
                if (Settings.muteMusic.Value)
                    value = 0;
                if (lastPlayer != null)
                    lastPlayer.Volume = Math.Max(value * SoundEngine.VOLUME_MULT, 0);
            }
            get => (lastPlayer?.Volume / SoundEngine.VOLUME_MULT) ?? 1;
        }

        /// <summary>
        /// Stop playback and set the current time to 0
        /// </summary>
        public static void Stop()
        {
            lastPlayer?.Stop();
            CurrentTime = TimeSpan.Zero;
        }

        /// <summary>
        /// Whether the active player is currently playing
        /// </summary>
        public static bool IsPlaying => lastPlayer?.State == PlaybackState.Playing;

        /// <summary>
        /// Gets the active player's total time as a <see cref="TimeSpan"/>
        /// </summary>
        public static TimeSpan TotalTime => TimeSpan.FromSeconds(lastPlayer?.Duration ?? 0);
        
        /// <summary>
        /// Gets or sets the active player's current timestamp as a <see cref="TimeSpan"/>
        /// </summary>
        public static TimeSpan CurrentTime
        {
            set => lastPlayer?.Seek(value - TimeSpan.FromMilliseconds(MusicOffset));
            get => TimeSpan.FromSeconds(lastPlayer == null ? 0 : TotalTime.TotalSeconds * lastPlayer.DataProvider.Position / lastPlayer.DataProvider.Length + MusicOffset / 1000d);
        }

        /// <summary>
        /// Whether the currently loaded music is an MP3
        /// </summary>
        public static bool IsMP3 { get; private set; } = false;
        /// <summary>
        /// Whether the currently loaded music is an OGG
        /// </summary>
        public static bool IsOGG { get; private set; } = false;

        /// <summary>
        /// Finds the most likely tempos between two millisecond timestamps in the background, assuming the tempo is constant between them
        /// </summary>
        /// <param name="start">The start position of the range to scan, in milliseconds</param>
        /// <param name="end">The end position of the range to scan, in milliseconds</param>
        /// <returns>Up to 3 tempos, best first, where each offset is the timestamp of the first beat in the range</returns>
        public static Task<List<TempoResult>> DetectTempo(long start, long end)
        {
            if (tempoProvider == null)
                return Task.FromResult<List<TempoResult>>([]);

            TempoProvider provider = tempoProvider;
            double musicOffset = MusicOffset;
            int sampleRate = provider.Format.SampleRate;

            // Timestamps are shifted from positions in the audio by the music offset
            double audioStart = Math.Max(0, start - musicOffset);
            double audioEnd = Math.Max(0, end - musicOffset);

            return Task.Run(() =>
            {
                float[] samples = provider.GetMono((int)(audioStart / 1000 * sampleRate), (int)(audioEnd / 1000 * sampleRate));

                return TempoDetector.Detect(samples, sampleRate).ConvertAll(n =>
                {
                    double beat = 60000 / n.BPM;
                    double offset = audioStart + n.Offset + musicOffset;

                    while (offset < Math.Max(0, start))
                        offset += beat;
                    return n with { Offset = offset };
                });
            });
        }
    }
}
