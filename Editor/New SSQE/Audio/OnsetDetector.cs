// Ported to C# from aubio (https://aubio.org), Copyright (C) 2003-2015 Paul Brossier
// aubio is free software under the GNU General Public License, version 3 or later:
// https://www.gnu.org/licenses/gpl-3.0.html

using System.Numerics;

namespace New_SSQE.Audio
{
    /// <summary>
    /// Finds note onsets in mono audio, equivalent to aubio's "complex" onset method with its default parameters
    /// </summary>
    internal class OnsetDetector
    {
        private const int HopSize = 256;
        private const int WindowSize = HopSize * 4;
        private const int Bins = WindowSize / 2 + 1;

        private const int Delay = (int)(4.6 * HopSize);
        private const double MinIntervalSeconds = 0.05;
        private const double SilenceDb = -70;
        private const double Threshold = 0.15;

        private const double WhiteningRelaxSeconds = 250;
        private const double WhiteningFloor = 1e-4;

        // Peak picking looks at the last 7 values and tests the one at index 5
        private const int PeakWindow = 7;
        private const int PeakIndex = 5;

        private readonly double[] window = new double[WindowSize];
        private readonly Complex[] frame = new Complex[WindowSize];

        private readonly double[] whiteningPeaks = new double[Bins];
        private readonly double[] prevMagnitude = new double[Bins];
        private readonly Complex[] prevPhase = new Complex[Bins];
        private readonly Complex[] prevPhase2 = new Complex[Bins];

        private readonly double[] history = new double[PeakWindow];
        private readonly double[] smoothed = new double[PeakWindow];
        private readonly double[] sorted = new double[PeakWindow];
        private readonly double[] peek = new double[3];

        private OnsetDetector()
        {
            for (int i = 0; i < WindowSize; i++)
                window[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / WindowSize));

            Array.Fill(whiteningPeaks, WhiteningFloor);
            Array.Fill(prevPhase, Complex.One);
            Array.Fill(prevPhase2, Complex.One);
        }

        /// <summary>
        /// Returns the sample positions of every onset found in <paramref name="samples"/>, in ascending order
        /// </summary>
        public static List<int> Find(float[] samples, int sampleRate) => new OnsetDetector().Run(samples, sampleRate);

        private List<int> Run(float[] samples, int sampleRate)
        {
            List<int> onsets = [];

            double decay = Math.Pow(0.001, HopSize / (double)sampleRate / WhiteningRelaxSeconds);
            int minInterval = (int)Math.Round(MinIntervalSeconds * sampleRate);
            int lastOnset = 0;

            for (int total = 0; total + HopSize <= samples.Length; total += HopSize)
            {
                double peak = PickPeak(Novelty(samples, total + HopSize - WindowSize, decay));

                if (peak > 0)
                {
                    int onset = total + (int)Math.Round(peak * HopSize);

                    if (IsSilent(samples, total) || lastOnset + minInterval >= onset || (lastOnset > 0 && Delay > onset))
                        continue;

                    lastOnset = Math.Max(Delay, onset);
                    onsets.Add(lastOnset - Delay);
                }
                else if (total <= Delay && !IsSilent(samples, total) && (total == 0 || lastOnset + minInterval < total))
                {
                    // The audio starts without silence
                    lastOnset = total + Delay;
                    onsets.Add(total);
                }
            }

            return onsets;
        }

        private static bool IsSilent(float[] samples, int start)
        {
            double energy = 0;
            for (int i = start; i < start + HopSize; i++)
                energy += samples[i] * (double)samples[i];

            return 10 * Math.Log10(energy / HopSize) < SilenceDb;
        }

        // Distance in the complex plane between each bin and the value predicted from the two frames before it
        private double Novelty(float[] samples, int start, double decay)
        {
            for (int i = 0; i < WindowSize; i++)
                frame[i] = start + i >= 0 ? samples[start + i] * window[i] : 0;

            Fourier.Transform(frame);
            double novelty = 0;

            for (int i = 0; i < Bins; i++)
            {
                double magnitude = frame[i].Magnitude;
                Complex phase = magnitude > 0 ? frame[i] / magnitude : Complex.One;

                // Adaptive whitening followed by log compression
                whiteningPeaks[i] = Math.Max(magnitude, Math.Max(decay * whiteningPeaks[i], WhiteningFloor));
                magnitude = Math.Log(magnitude / whiteningPeaks[i] + 1);

                Complex predicted = prevPhase[i] * prevPhase[i] * Complex.Conjugate(prevPhase2[i]);
                double cos = predicted.Real * phase.Real + predicted.Imaginary * phase.Imaginary;
                double prev = prevMagnitude[i];

                novelty += Math.Sqrt(Math.Abs(prev * prev + magnitude * magnitude - 2 * prev * magnitude * cos));

                prevPhase2[i] = prevPhase[i];
                prevPhase[i] = phase;
                prevMagnitude[i] = magnitude;
            }

            return novelty;
        }

        // Returns the interpolated position of a peak in the last 3 thresholded values, or 0 if there is none
        private double PickPeak(double novelty)
        {
            Array.Copy(history, 1, history, 0, PeakWindow - 1);
            history[^1] = novelty;
            history.CopyTo(smoothed, 0);

            // Forwards and backwards, to cancel out the filter's delay
            LowPass(smoothed);
            Array.Reverse(smoothed);
            LowPass(smoothed);
            Array.Reverse(smoothed);

            smoothed.CopyTo(sorted, 0);
            Array.Sort(sorted);

            peek[0] = peek[1];
            peek[1] = peek[2];
            peek[2] = smoothed[PeakIndex] - sorted[PeakWindow / 2] - smoothed.Average() * Threshold;

            if (peek[1] <= peek[0] || peek[1] <= peek[2] || peek[1] <= 0)
                return 0;
            return 1 + 0.5 * (peek[0] - peek[2]) / (peek[0] - 2 * peek[1] + peek[2]);
        }

        private static void LowPass(double[] values)
        {
            double x1 = 0, x2 = 0, y1 = 0;

            for (int i = 0; i < values.Length; i++)
            {
                double x = values[i];
                double y = 0.15998789 * x + 0.31997577 * x1 + 0.15998789 * x2 - 0.23484048 * y1;

                (x2, x1, y1) = (x1, x, y);
                values[i] = y;
            }
        }
    }
}
