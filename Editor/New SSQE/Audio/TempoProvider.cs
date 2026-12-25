using New_SSQE.Services;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Metadata.Models;
using SoundFlow.Structs;
using SoundTouch;

namespace New_SSQE.Audio
{
    internal class TempoProvider : ISoundDataProvider
    {
        private readonly float[] _samples;
        private readonly int _sampleRate;
        private readonly SampleFormat _sampleFormat;
        private readonly AudioFormat _format;
        private int _position = 0;
        private double _playbackPosition = 0;

        public int SampleRate => _sampleRate;
        public SampleFormat SampleFormat => _sampleFormat;
        public AudioFormat Format => _format;
        public int Length => _samples.Length;

        public bool CanSeek { get; private set; } = true;
        public bool IsDisposed { get; private set; } = false;
        public SoundFormatInfo? FormatInfo { get; private set; } = null;

        public event EventHandler<EventArgs>? EndOfStreamReached;
        public event EventHandler<PositionChangedEventArgs>? PositionChanged;

        private readonly SoundTouchProcessor _processor;
        private readonly float[] _buffer = new float[1024];

        public float Tempo
        {
            get => (float)_processor.Rate;
            set
            {
                if (_processor.Rate != value)
                {
                    _processor.Clear();
                    _processor.Rate = value;
                    Seek(Position);
                }
            }
        }

        public int Position => (int)_playbackPosition;

        public TempoProvider(float[] samples, AudioFormat format)
        {
            _samples = samples;
            _sampleRate = format.SampleRate;
            _sampleFormat = format.Format;
            _format = format;

            _processor = new()
            {
                SampleRate = format.SampleRate,
                Channels = format.Channels
            };
        }

        private void FillSTSamples(int samplesNeeded)
        {
            int channels = _format.Channels;

            while (_processor.AvailableSamples < samplesNeeded)
            {
                try
                {
                    int samplesLeft = _samples.Length - _position;

                    if (samplesLeft <= 0)
                    {
                        _processor.Flush();
                        break;
                    }

                    int toFill = Math.Min(samplesLeft, _buffer.Length);
                    Array.Copy(_samples, _position, _buffer, 0, toFill);

                    _processor.PutSamples(_buffer, toFill / channels);
                    _position += toFill;
                }
                catch { }
            }
        }

        public int ReadBytes(Span<float> buffer)
        {
            if (IsDisposed)
                return 0;

            int samplesLeft = _samples.Length - _position;

            if (samplesLeft <= 0)
            {
                EndOfStreamReached?.Invoke(this, EventArgs.Empty);
                return 0;
            }

            int toServe = Math.Min(samplesLeft, buffer.Length);
            int channels = _format.Channels;

            FillSTSamples(toServe);
            _processor.ReceiveSamples(buffer, toServe / channels);

            _playbackPosition += toServe * Tempo;
            PositionChanged?.Invoke(this, new(Position));
            return toServe;
        }

        /// <summary>
        /// Equivalent to <see cref="ReadBytes(Span{float})"/> without tempo scaling
        /// </summary>
        /// <param name="buffer">The buffer to write the bytes to</param>
        /// <returns>The number of bytes read</returns>
        public int ReadBytesRaw(Span<float> buffer)
        {
            if (IsDisposed)
                return 0;

            int samplesLeft = _samples.Length - _position;

            if (samplesLeft <= 0)
            {
                EndOfStreamReached?.Invoke(this, EventArgs.Empty);
                return 0;
            }

            int toServe = Math.Min(samplesLeft, buffer.Length);
            _samples.AsSpan().Slice(_position, toServe).CopyTo(buffer);

            _position += toServe;
            _playbackPosition = _position;
            PositionChanged?.Invoke(this, new(Position));
            return toServe;
        }

        public void Seek(int sampleOffset)
        {
            _processor.Clear();
            _position = Math.Clamp(sampleOffset, 0, _samples.Length);
            _playbackPosition = _position;
        }

        /// <summary>
        /// Copies a range of audio mixed down to mono, without affecting playback
        /// </summary>
        /// <param name="startFrame">The first frame to copy</param>
        /// <param name="endFrame">The frame to stop at</param>
        public float[] GetMono(int startFrame, int endFrame)
        {
            int channels = _format.Channels;
            int frames = _samples.Length / channels;

            startFrame = Math.Clamp(startFrame, 0, frames);
            endFrame = Math.Clamp(endFrame, startFrame, frames);

            float[] mono = new float[endFrame - startFrame];

            for (int i = 0; i < mono.Length; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                    sum += _samples[(startFrame + i) * channels + c];
                mono[i] = sum / channels;
            }

            return mono;
        }

        public void Dispose()
        {
            if (!IsDisposed)
                IsDisposed = true;
            EndOfStreamReached = null;
            PositionChanged = null;
        }
    }
}
