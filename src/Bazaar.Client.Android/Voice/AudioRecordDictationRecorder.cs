using Android.Media;
using Bazaar.Client.Mobile.Voice;

namespace Bazaar.Client.Android.Voice;

/// <summary>
/// Records the microphone while the radial's centre is held (doc 29 Radial and dictation): 16 kHz mono, returned as float32
/// samples. The activity must hold RECORD_AUDIO; without it <see cref="Start"/> records nothing and <see cref="Finish"/> returns
/// empty, so nothing is transcribed. Audio stays in memory and is dropped on teardown (doc 29: process death discards audio).
/// UNVERIFIED on device: this head cannot be built in CI.
/// </summary>
public sealed class AudioRecordDictationRecorder : IDictationRecorder
{
    private const int SampleRate = 16_000;
    private readonly object _gate = new();
    private AudioRecord? _record;
    private Thread? _reader;
    private volatile bool _running;
    private readonly List<short> _samples = [];

    /// <inheritdoc />
    public void Start()
    {
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _samples.Clear();
            var min = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
            if (min <= 0)
            {
                return;
            }

            try
            {
                var record = new AudioRecord(AudioSource.Mic, SampleRate, ChannelIn.Mono, Encoding.Pcm16bit, min * 2);
                if (record.State != State.Initialized)
                {
                    record.Release();
                    return;
                }

                _record = record;
                _running = true;
                record.StartRecording();
                _reader = new Thread(() => Pump(record, min)) { IsBackground = true };
                _reader.Start();
            }
            catch (Java.Lang.SecurityException)
            {
                // No microphone permission: nothing records.
            }
        }
    }

    /// <inheritdoc />
    public ReadOnlyMemory<float> Finish()
    {
        Thread? reader;
        lock (_gate)
        {
            _running = false;
            reader = _reader;
            _reader = null;
        }

        reader?.Join(500);
        lock (_gate)
        {
            _record?.Stop();
            _record?.Release();
            _record = null;
            var floats = new float[_samples.Count];
            for (var i = 0; i < floats.Length; i++)
            {
                floats[i] = _samples[i] / 32768f;
            }

            _samples.Clear();
            return floats;
        }
    }

    private void Pump(AudioRecord record, int size)
    {
        var buffer = new short[size];
        while (_running)
        {
            var read = record.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                continue;
            }

            lock (_gate)
            {
                _samples.AddRange(buffer.AsSpan(0, read).ToArray());
            }
        }
    }
}
