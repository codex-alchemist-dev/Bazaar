using Android.Content;
using Android.OS;
using Android.Speech;
using Bazaar.Client.Mobile.Voice;

namespace Bazaar.Client.Android.Voice;

/// <summary>
/// Turns the recorded audio into a raw transcript with the platform's on-device recogniser (doc 29 Voice pipeline). The local
/// inference module's Whisper decoder is not implemented yet (<c>WhisperCpuBackend</c>), so this is the platform speech recogniser
/// behind <see cref="IDictationTranscriber"/>; the Whisper backend replaces it when it exists. The audio is fed to the recogniser
/// as its audio source (API 33 and later, below the minimum API 35), and only an on-device recogniser is used, so no audio leaves
/// the phone. With no on-device recogniser the transcript is empty and nothing is placed. UNVERIFIED on device.
/// </summary>
public sealed class SpeechRecognizerTranscriber(Context context) : IDictationTranscriber
{
    /// <inheritdoc />
    public async Task<string> TranscribeAsync(ReadOnlyMemory<float> samples, CancellationToken ct)
    {
        if (samples.IsEmpty || !SpeechRecognizer.IsOnDeviceRecognitionAvailable(context))
        {
            return "";
        }

        var pipe = ParcelFileDescriptor.CreatePipe()!;
        var read = pipe[0]!;
        var write = pipe[1]!;
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recognizer = SpeechRecognizer.CreateOnDeviceSpeechRecognizer(context);
        using var registration = ct.Register(() => done.TrySetCanceled(ct));
        try
        {
            recognizer.SetRecognitionListener(new Listener(done));
            var intent = new Intent(RecognizerIntent.ActionRecognizeSpeech)
                .PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm)
                .PutExtra(RecognizerIntent.ExtraAudioSource, read)
                .PutExtra(RecognizerIntent.ExtraAudioSourceChannelCount, 1)
                .PutExtra(RecognizerIntent.ExtraAudioSourceSamplingRate, 16_000)
                .PutExtra(RecognizerIntent.ExtraAudioSourceEncoding, (int)global::Android.Media.Encoding.Pcm16bit);
            recognizer.StartListening(intent);

            _ = Task.Run(() =>
            {
                using var output = new global::Android.OS.ParcelFileDescriptor.AutoCloseOutputStream(write);
                var bytes = new byte[samples.Length * 2];
                var span = samples.Span;
                for (var i = 0; i < span.Length; i++)
                {
                    var value = (short)Math.Clamp((int)(span[i] * 32767f), short.MinValue, short.MaxValue);
                    bytes[2 * i] = (byte)(value & 0xFF);
                    bytes[(2 * i) + 1] = (byte)((value >> 8) & 0xFF);
                }

                output.Write(bytes, 0, bytes.Length);
            }, ct);

            return await done.Task.ConfigureAwait(false);
        }
        finally
        {
            recognizer.Destroy();
            read.Close();
        }
    }

    private sealed class Listener(TaskCompletionSource<string> done) : Java.Lang.Object, IRecognitionListener
    {
        public void OnResults(Bundle? results) =>
            done.TrySetResult(results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault() ?? "");

        // Any recogniser error means no transcript. Nothing is placed and nothing is sent.
        public void OnError(SpeechRecognizerError error) => done.TrySetResult("");

        public void OnBeginningOfSpeech() { }

        public void OnBufferReceived(byte[]? buffer) { }

        public void OnEndOfSpeech() { }

        public void OnEvent(int eventType, Bundle? @params) { }

        public void OnPartialResults(Bundle? partialResults) { }

        public void OnReadyForSpeech(Bundle? @params) { }

        public void OnRmsChanged(float rmsdB) { }
    }
}
