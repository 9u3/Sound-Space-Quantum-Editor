using New_SSQE.NewGUI;
using New_SSQE.NewGUI.Base;
using New_SSQE.Preferences;
using New_SSQE.Services;
using OpenTK.Graphics.OpenGL;
using System.Numerics;

namespace New_SSQE.Audio
{
    // Log-frequency spectrogram of the loaded song, drawn behind the track like the waveform.
    // The STFT runs on a background thread; the texture is uploaded on the GL thread once it's ready.
    internal static class Spectrogram
    {
        private const int FftSize = 2048;
        private const int Rows = 128;
        private const float MinFrequency = 40;
        private const float MaxFrequency = 16000;
        private const float DynamicRangeDb = 72;
        private const double TargetHopSeconds = 0.008;
        private const TextureUnit Unit = TextureUnit.Texture5;

        private record Result(byte[] Pixels, int Columns, double HopSeconds, int Generation);

        private static Result? ready;
        private static int generation;

        private static int texture = -1;
        private static int columns;
        private static double hopSeconds;

        private static int vao = -1;
        private static int vbo = -1;

        public static void Load(TempoProvider provider)
        {
            int gen = Interlocked.Increment(ref generation);

            int channels = Math.Max(1, provider.Format.Channels);
            int sampleRate = provider.FormatInfo?.SampleRate ?? SoundEngine.SAMPLE_RATE;
            float[] mono = ReadMono(provider, channels);

            // Cap columns at the GPU's texture size so long songs still fit in one texture
            GL.GetInteger(GetPName.MaxTextureSize, out int maxSize);
            maxSize = Math.Max(1024, maxSize);

            Task.Run(() =>
            {
                try
                {
                    Result result = Compute(mono, sampleRate, maxSize, gen);
                    if (gen == Volatile.Read(ref generation))
                        Volatile.Write(ref ready, result);
                }
                catch (Exception ex)
                {
                    Logging.Log("Failed to compute spectrogram", LogSeverity.WARN, ex);
                }
            });
        }

        public static void Reset()
        {
            Interlocked.Increment(ref generation);
            Volatile.Write(ref ready, null);
            columns = 0;
        }

        private static float[] ReadMono(TempoProvider provider, int channels)
        {
            provider.Seek(0);

            List<float> mono = [];
            float[] buffer = new float[4096 * channels];

            while (true)
            {
                int len = provider.ReadBytesRaw(buffer);
                if (len <= 0)
                    break;

                for (int i = 0; i + channels <= len; i += channels)
                {
                    float sum = 0;
                    for (int c = 0; c < channels; c++)
                        sum += buffer[i + c];
                    mono.Add(sum / channels);
                }
            }

            provider.Seek(0);
            return [.. mono];
        }

        private static Result Compute(float[] samples, int sampleRate, int maxColumns, int gen)
        {
            int hop = Math.Max(1, (int)(sampleRate * TargetHopSeconds));
            int cols = Math.Max(1, samples.Length / hop);

            if (cols > maxColumns)
            {
                hop = (int)Math.Ceiling(samples.Length / (double)maxColumns);
                cols = Math.Max(1, samples.Length / hop);
            }

            float[] window = new float[FftSize];
            for (int i = 0; i < FftSize; i++)
                window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (FftSize - 1));

            // Each row covers a log-spaced band of FFT bins
            float binHz = sampleRate / (float)FftSize;
            float maxHz = Math.Min(MaxFrequency, sampleRate / 2f);
            int[] rowStart = new int[Rows];
            int[] rowEnd = new int[Rows];

            for (int r = 0; r < Rows; r++)
            {
                float lo = MinFrequency * MathF.Pow(maxHz / MinFrequency, r / (float)Rows);
                float hi = MinFrequency * MathF.Pow(maxHz / MinFrequency, (r + 1) / (float)Rows);

                rowStart[r] = Math.Clamp((int)(lo / binHz), 1, FftSize / 2 - 1);
                rowEnd[r] = Math.Clamp((int)Math.Ceiling(hi / binHz), rowStart[r] + 1, FftSize / 2);
            }

            float[] db = new float[cols * Rows];
            Complex[] frame = new Complex[FftSize];
            float maxDb = float.MinValue;

            for (int col = 0; col < cols; col++)
            {
                if ((col & 255) == 0 && gen != Volatile.Read(ref generation))
                    throw new OperationCanceledException();

                int center = col * hop + hop / 2;
                int start = center - FftSize / 2;

                for (int i = 0; i < FftSize; i++)
                {
                    int s = start + i;
                    frame[i] = s >= 0 && s < samples.Length ? samples[s] * window[i] : 0;
                }

                Fft(frame);

                for (int r = 0; r < Rows; r++)
                {
                    float peak = 0;
                    for (int b = rowStart[r]; b < rowEnd[r]; b++)
                        peak = Math.Max(peak, (float)frame[b].Magnitude);

                    float value = 20 * MathF.Log10(peak + 1e-9f);
                    db[col * Rows + r] = value;
                    maxDb = Math.Max(maxDb, value);
                }
            }

            // Texture layout: width = columns (time), height = rows (low frequencies first)
            byte[] pixels = new byte[cols * Rows];
            for (int col = 0; col < cols; col++)
            {
                for (int r = 0; r < Rows; r++)
                {
                    float norm = (db[col * Rows + r] - (maxDb - DynamicRangeDb)) / DynamicRangeDb;
                    pixels[r * cols + col] = (byte)(Math.Clamp(norm, 0, 1) * 255);
                }
            }

            return new(pixels, cols, hop / (double)sampleRate, gen);
        }

        // In-place iterative radix-2 FFT
        private static void Fft(Complex[] data)
        {
            int n = data.Length;

            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                    j ^= bit;
                j ^= bit;

                if (i < j)
                    (data[i], data[j]) = (data[j], data[i]);
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                double angle = -2 * Math.PI / len;
                Complex step = new(Math.Cos(angle), Math.Sin(angle));

                for (int i = 0; i < n; i += len)
                {
                    Complex w = Complex.One;

                    for (int k = 0; k < len / 2; k++)
                    {
                        Complex even = data[i + k];
                        Complex odd = data[i + k + len / 2] * w;

                        data[i + k] = even + odd;
                        data[i + k + len / 2] = even - odd;
                        w *= step;
                    }
                }
            }
        }

        private static unsafe void Upload(Result result)
        {
            if (texture < 0)
                texture = GL.GenTexture();

            GL.ActiveTexture(Unit);
            GLState.EnableTexture(texture);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 1);

            fixed (byte* ptr = result.Pixels)
                GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.R8, result.Columns, Rows, 0, PixelFormat.Red, PixelType.UnsignedByte, (nint)ptr);

            GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 4);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

            columns = result.Columns;
            hopSeconds = result.HopSeconds;
        }

        // startX: screen x of the song's 0ms; msToPx: track zoom
        public static void Render(float startX, float msToPx, float top, float height)
        {
            Result? pending = Interlocked.Exchange(ref ready, null);
            if (pending != null && pending.Generation == Volatile.Read(ref generation))
                Upload(pending);

            if (columns <= 0)
                return;

            if (vao < 0)
                (vao, vbo) = GLState.NewVAO_VBO(2, 2);

            float x0 = startX + Waveform.Offset * msToPx;
            float x1 = x0 + (float)(columns * hopSeconds * 1000) * msToPx;
            float y0 = top;
            float y1 = top + height;

            // Low frequencies (texture v = 0) along the bottom edge
            GLState.BufferData(vbo, [
                x0, y1, 0, 0,
                x1, y1, 1, 0,
                x1, y0, 1, 1,
                x0, y1, 0, 0,
                x1, y0, 1, 1,
                x0, y0, 0, 1
            ]);

            GLState.EnableTextureUnit(Shader.Spectrogram, Unit);
            GLState.EnableTexture(texture);
            GLState.DrawTriangles(vao, 0, 6);
        }
    }
}
