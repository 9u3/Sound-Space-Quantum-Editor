// Ported to C# from ArrowVortex (https://github.com/uvcat7/ArrowVortex), src/Editor/FindTempo.cpp
// by Bram 'Fietsemaker' van de Wetering and the ArrowVortex contributors
// ArrowVortex is free software under the GNU General Public License, version 3 or later:
// https://www.gnu.org/licenses/gpl-3.0.html

using System.Numerics;

namespace New_SSQE.Audio
{
    /// <param name="BPM">The detected BPM</param>
    /// <param name="Offset">Position of the first beat, in milliseconds from the start of the audio that was scanned</param>
    /// <param name="Fitness">How well the BPM fits, only comparable with results from the same scan</param>
    internal record TempoResult(double BPM, double Offset, double Fitness);

    /// <summary>
    /// Finds the most likely BPMs of a song with a constant tempo
    /// <para>For each possible beat length, every onset is wrapped into a single beat. The better they line up, the better the beat length fits.</para>
    /// </summary>
    internal class TempoDetector
    {
        private const double MinBPM = 89;
        private const double MaxBPM = 205;
        private const int MaxResults = 3;

        // Beat lengths are scanned in steps of this many samples before refining around the best ones
        private const int CoarseStep = 10;
        private const int CoarseDownsample = 3;

        private readonly record struct Onset(int Position, double Strength);

        private readonly float[] samples;
        private readonly int sampleRate;
        private readonly Onset[] onsets;

        private readonly int minInterval;
        private readonly int maxInterval;
        private double[] biasCurve = new double[4];

        private TempoDetector(float[] samples, int sampleRate)
        {
            this.samples = samples;
            this.sampleRate = sampleRate;

            minInterval = (int)(sampleRate * 60 / MaxBPM + 0.5);
            maxInterval = (int)(sampleRate * 60 / MinBPM + 0.5);

            List<int> positions = OnsetDetector.Find(samples, sampleRate);
            onsets = new Onset[positions.Count];

            // ArrowVortex only weighs the first 100 onsets by their volume
            for (int i = 0; i < onsets.Length; i++)
                onsets[i] = new(positions[i], i < 100 ? Volume(positions[i]) : 1);
        }

        /// <summary>
        /// Returns up to 3 possible tempos, best first, or an empty list if there is nothing to detect. This can take a few seconds
        /// </summary>
        /// <param name="samples">Mono audio</param>
        public static List<TempoResult> Detect(float[] samples, int sampleRate)
        {
            TempoDetector detector = new(samples, sampleRate);
            if (detector.onsets.Length < 2)
                return [];

            List<TempoResult> results = detector.FindTempos();
            return [.. results.Select(n => n with { Offset = detector.FindOffset(n.BPM) * 1000 })];
        }

        private double Volume(int position)
        {
            int start = Math.Max(0, position - 100);
            int end = Math.Min(samples.Length, position + 100);

            double sum = 0;
            for (int i = start; i < end; i++)
                sum += Math.Abs(samples[i]);
            return sum / Math.Max(1, end - start);
        }

        private double SamplesPerBeat(double bpm) => sampleRate * 60 / bpm;



        // Onsets wrapped into one beat, with a window to measure how many are close to a position
        private class Beat
        {
            private readonly double[] window;
            private readonly double[] strengths;
            private readonly int[] positions;

            private int length;

            public Beat(int onsetCount, int maxLength, int windowSize)
            {
                positions = new int[onsetCount];
                strengths = new double[maxLength + 2];
                window = new double[windowSize];

                for (int i = 0; i < windowSize; i++)
                    window[i] = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (windowSize - 1));
            }

            public void Wrap(Onset[] onsets, int interval, int downsample)
            {
                length = interval >> downsample;
                Array.Clear(strengths);

                for (int i = 0; i < onsets.Length; i++)
                    Add(i, (onsets[i].Position % interval) >> downsample, onsets[i].Strength);
            }

            public void Wrap(Onset[] onsets, double interval, bool useStrength)
            {
                length = (int)(interval + 0.5);
                Array.Clear(strengths);

                for (int i = 0; i < onsets.Length; i++)
                    Add(i, (int)(onsets[i].Position % interval), useStrength ? onsets[i].Strength : 1);
            }

            private void Add(int index, int position, double strength)
            {
                positions[index] = position;
                strengths[position] += strength;
            }

            public (double Support, int Position) FindBest()
            {
                double best = 0;
                int bestPosition = 0;

                foreach (int position in positions)
                {
                    double support = Support(position) + Support((position + length / 2) % length) * 0.5;

                    if (support > best)
                    {
                        best = support;
                        bestPosition = position;
                    }
                }

                return (best, bestPosition);
            }

            private double Support(int position)
            {
                int start = position - window.Length / 2;
                int end = position + window.Length / 2;
                double support = 0;

                if (start < 0)
                {
                    support += Dot(start + length, 0, -start);
                    start = 0;
                }
                if (end > length)
                {
                    int wrapped = end - length;
                    support += Dot(0, window.Length - wrapped, wrapped);
                    end = length;
                }

                // ArrowVortex restarts the window here if the start was wrapped, which this keeps for matching results
                return support + Dot(start, 0, end - start);
            }

            private double Dot(int strengthIndex, int windowIndex, int count)
            {
                ReadOnlySpan<double> a = strengths.AsSpan(strengthIndex, count);
                ReadOnlySpan<double> b = window.AsSpan(windowIndex, count);

                Vector<double> sums = Vector<double>.Zero;
                int i = 0;

                for (; i <= count - Vector<double>.Count; i += Vector<double>.Count)
                    sums += new Vector<double>(a[i..]) * new Vector<double>(b[i..]);

                double sum = Vector.Sum(sums);
                for (; i < count; i++)
                    sum += a[i] * b[i];
                return sum;
            }
        }



        // Longer beats gather more support by chance, so a cubic curve is fitted to the support and subtracted
        private double Bias(double interval)
        {
            double x = BiasX(interval);
            return biasCurve[0] + x * (biasCurve[1] + x * (biasCurve[2] + x * biasCurve[3]));
        }

        // Maps beat lengths to [-1, 1] to keep the fit numerically stable
        private double BiasX(double interval) => 2 * (interval - minInterval) / (maxInterval - minInterval) - 1;

        private void FitBias(List<int> intervals, double[] support)
        {
            const int size = 4;
            double[,] m = new double[size, size + 1];

            foreach (int interval in intervals)
            {
                double x = BiasX(interval);
                double[] powers = [1, x, x * x, x * x * x];

                for (int r = 0; r < size; r++)
                {
                    for (int c = 0; c < size; c++)
                        m[r, c] += powers[r] * powers[c];
                    m[r, size] += powers[r] * support[interval - minInterval];
                }
            }

            // Gauss-Jordan elimination, the matrix is symmetric positive definite so it needs no pivoting
            for (int p = 0; p < size; p++)
            {
                for (int r = 0; r < size; r++)
                {
                    if (r == p)
                        continue;

                    double factor = m[r, p] / m[p, p];
                    for (int c = p; c <= size; c++)
                        m[r, c] -= factor * m[p, c];
                }
            }

            biasCurve = [.. Enumerable.Range(0, size).Select(n => m[n, size] / m[n, n])];
        }

        private void MeasureSupport(List<int> intervals, double[] support)
        {
            // Leaves a core free so the editor stays responsive
            ParallelOptions options = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };

            Parallel.ForEach(intervals, options,
                () => new Beat(onsets.Length, maxInterval >> CoarseDownsample, 2048 >> CoarseDownsample),
                (interval, _, beat) =>
                {
                    beat.Wrap(onsets, interval, CoarseDownsample);
                    support[interval - minInterval] = beat.FindBest().Support;
                    return beat;
                },
                _ => { });
        }

        private List<TempoResult> FindTempos()
        {
            int count = maxInterval - minInterval;
            double[] fitness = new double[count];

            List<int> coarse = [];
            for (int i = 0; i < count; i += CoarseStep)
                coarse.Add(minInterval + i);

            MeasureSupport(coarse, fitness);
            FitBias(coarse, fitness);

            foreach (int interval in coarse)
                fitness[interval - minInterval] -= Bias(interval);

            // Fill in the beat lengths around the ones that stand out
            double threshold = coarse.Max(n => fitness[n - minInterval]) * 0.4;
            List<int> peaks = [.. coarse.Select(n => n - minInterval).Where(n => fitness[n] > threshold)];

            HashSet<int> toRefine = [];
            foreach (int peak in peaks)
                for (int i = Math.Max(0, peak - CoarseStep); i < Math.Min(count, peak + CoarseStep); i++)
                    if (i % CoarseStep != 0)
                        toRefine.Add(minInterval + i);

            List<int> refined = [.. toRefine];
            MeasureSupport(refined, fitness);

            foreach (int interval in refined)
                fitness[interval - minInterval] = Math.Max(fitness[interval - minInterval] - Bias(interval), 0.1);

            List<TempoResult> results = [];
            foreach (int peak in peaks)
            {
                int best = Enumerable.Range(peak - CoarseStep, CoarseStep * 2).Where(n => n >= 0 && n < count).MaxBy(n => fitness[n]);
                results.Add(new(sampleRate * 60d / (best + minInterval), 0, fitness[best]));
            }

            results = RemoveDuplicates(results.OrderByDescending(n => n.Fitness));

            // Scored at full precision from here on
            Beat precise = new(onsets.Length, maxInterval, 2048);
            results = [.. results.Select(n => n with { BPM = RoundBPM(precise, n.BPM) })];

            // Too close to call, so ask for a second opinion
            if (results.Count >= 2 && results[0].Fitness / results[1].Fitness < 1.05)
                results = [.. results.Select(n => n with { Fitness = PreciseFitness(precise, n.BPM) }).OrderByDescending(n => n.Fitness)];

            return [.. results.Take(MaxResults)];
        }

        private double PreciseFitness(Beat beat, double bpm)
        {
            double interval = SamplesPerBeat(bpm);
            beat.Wrap(onsets, interval, true);
            return beat.FindBest().Support - Bias(interval);
        }

        // Drops anything that's nearly the same as, double, or half of a better result
        private static List<TempoResult> RemoveDuplicates(IEnumerable<TempoResult> sorted)
        {
            List<TempoResult> results = [];

            foreach (TempoResult result in sorted)
                if (!results.Any(n => new[] { 0.5, 1, 2 }.Any(m => Math.Abs(result.BPM - n.BPM * m) < 0.1)))
                    results.Add(result);

            return results;
        }

        private double RoundBPM(Beat beat, double bpm)
        {
            double rounded = Math.Round(bpm);
            double diff = Math.Abs(bpm - rounded);

            if (diff < 0.01 || (diff < 0.05 && PreciseFitness(beat, rounded) > PreciseFitness(beat, bpm) * 0.99))
                return rounded;
            return bpm;
        }



        // Returns the position of the first beat in seconds
        private double FindOffset(double bpm)
        {
            double interval = SamplesPerBeat(bpm);

            Beat beat = new(onsets.Length, (int)(interval + 1), 1024);
            beat.Wrap(onsets, interval, false);

            double offset = beat.FindBest().Position;
            double offbeat = (offset + interval / 2) % interval;

            // Onsets often line up with both, but the volume rises more on the actual beat
            return (VolumeRise(offset, interval) >= VolumeRise(offbeat, interval) ? offset : offbeat) / sampleRate;
        }

        // Sums how much louder the audio is right after each beat than right before it
        private double VolumeRise(double offset, double interval)
        {
            int width = sampleRate / 20;
            double total = 0;

            for (double position = offset; position < samples.Length - width; position += interval)
            {
                int center = (int)position;
                if (center < width)
                    continue;

                double rise = 0;
                for (int i = 0; i < width; i++)
                    rise += Math.Abs(samples[center + i]) - Math.Abs(samples[center - 1 - i]);
                total += Math.Max(0, rise / width);
            }

            return total;
        }
    }
}
