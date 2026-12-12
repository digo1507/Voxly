using System.IO;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;
using Whisper.net.Ggml;

namespace TextToMic;

internal sealed record ConversationAudioSource(
    string DeviceId,
    string DisplayName,
    bool IsLoopback);

internal sealed class LocalConversationAudio : IDisposable
{
    private static readonly string ModelPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Voxly",
        "models",
        "ggml-base.bin");
    private static readonly Guid IeeeFloatSubFormat =
        new("00000003-0000-0010-8000-00aa00389b71");
    private readonly object _audioLock = new();
    private readonly SemaphoreSlim _transcriptionLock = new(1, 1);
    private readonly MemoryStream _utteranceBuffer = new();
    private readonly CancellationTokenSource _lifetime = new();
    private WhisperFactory? _whisperFactory;
    private WhisperProcessor? _whisperProcessor;
    private IWaveIn? _capture;
    private MMDevice? _captureDevice;
    private DateTime _lastSpeechAt;
    private TimeSpan _speechDuration;
    private bool _speechDetected;
    private int _paused;

    public event Action<string>? TranscriptReady;
    public event Action<string>? StatusChanged;
    public event Action<string>? ErrorOccurred;

    public static async Task<LocalConversationAudio> CreateAsync(
        Action<string>? status,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        if (!File.Exists(ModelPath))
        {
            status?.Invoke("Descargando Whisper Base para transcribir localmente...");
            var temporaryPath = ModelPath + ".partial";
            try
            {
                using var modelStream = await WhisperGgmlDownloader.Default
                    .GetGgmlModelAsync(GgmlType.Base, cancellationToken: cancellationToken);
                await using (var fileStream = new FileStream(
                                 temporaryPath,
                                 FileMode.Create,
                                 FileAccess.Write,
                                 FileShare.None,
                                 81920,
                                 useAsync: true))
                {
                    await modelStream.CopyToAsync(fileStream, cancellationToken);
                }

                File.Move(temporaryPath, ModelPath, overwrite: true);
            }
            catch
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }

                throw;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var factory = WhisperFactory.FromPath(ModelPath);
        try
        {
            var processor = factory.CreateBuilder()
                .WithLanguage("es")
                .Build();
            return new LocalConversationAudio(factory, processor);
        }
        catch
        {
            factory.Dispose();
            throw;
        }
    }

    private LocalConversationAudio(
        WhisperFactory whisperFactory,
        WhisperProcessor whisperProcessor)
    {
        _whisperFactory = whisperFactory;
        _whisperProcessor = whisperProcessor;
    }

    public void Start(ConversationAudioSource source)
    {
        if (_capture is not null)
        {
            throw new InvalidOperationException("La captura de conversación ya está activa.");
        }

        using var enumerator = new MMDeviceEnumerator();
        _captureDevice = enumerator.GetDevice(source.DeviceId);
        _capture = source.IsLoopback
            ? new WasapiLoopbackCapture(_captureDevice)
            : new WasapiCapture(_captureDevice);
        _capture.DataAvailable += Capture_DataAvailable;
        _capture.RecordingStopped += Capture_RecordingStopped;
        try
        {
            SetPaused(false);
            _capture.StartRecording();
        }
        catch
        {
            SetPaused(true);
            _capture.DataAvailable -= Capture_DataAvailable;
            _capture.RecordingStopped -= Capture_RecordingStopped;
            _capture.Dispose();
            _capture = null;
            _captureDevice.Dispose();
            _captureDevice = null;
            throw;
        }
    }

    public void SetPaused(bool paused)
    {
        Volatile.Write(ref _paused, paused ? 1 : 0);
    }

    public void StopCapture()
    {
        var capture = _capture;
        if (capture is null)
        {
            return;
        }

        _capture = null;
        capture.DataAvailable -= Capture_DataAvailable;
        capture.RecordingStopped -= Capture_RecordingStopped;
        try
        {
            capture.StopRecording();
        }
        catch (Exception exception)
        {
            ErrorOccurred?.Invoke($"No se pudo detener la captura de audio: {exception.Message}");
        }
        finally
        {
            capture.Dispose();
            _captureDevice?.Dispose();
            _captureDevice = null;

            lock (_audioLock)
            {
                ResetUtterance();
            }
        }
    }

    private void Capture_DataAvailable(object? sender, WaveInEventArgs e)
    {
        if (Volatile.Read(ref _paused) != 0 ||
            sender is not IWaveIn capture ||
            e.BytesRecorded <= 0)
        {
            return;
        }

        try
        {
            var rms = CalculateRms(e.Buffer, e.BytesRecorded, capture.WaveFormat);
            byte[]? completedUtterance = null;
            lock (_audioLock)
            {
                var speechPresent = rms >= 0.012f;
                if (speechPresent)
                {
                    _speechDetected = true;
                    _lastSpeechAt = DateTime.UtcNow;
                    _speechDuration += TimeSpan.FromSeconds(
                        (double)e.BytesRecorded / capture.WaveFormat.AverageBytesPerSecond);
                }

                if (_speechDetected)
                {
                    _utteranceBuffer.Write(e.Buffer, 0, e.BytesRecorded);
                    var silenceDuration = DateTime.UtcNow - _lastSpeechAt;
                    var maximumUtteranceBytes =
                        capture.WaveFormat.AverageBytesPerSecond * 18L;
                    if (silenceDuration >= TimeSpan.FromMilliseconds(850) ||
                        _utteranceBuffer.Length >= maximumUtteranceBytes)
                    {
                        if (_speechDuration >= TimeSpan.FromMilliseconds(350))
                        {
                            completedUtterance = _utteranceBuffer.ToArray();
                        }

                        ResetUtterance();
                    }
                }
            }

            if (completedUtterance is not null)
            {
                _ = TranscribeUtteranceAsync(
                    completedUtterance,
                    capture.WaveFormat,
                    _lifetime.Token);
            }
        }
        catch (Exception exception)
        {
            ErrorOccurred?.Invoke($"Error al capturar el audio: {exception.Message}");
        }
    }

    private void Capture_RecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            ErrorOccurred?.Invoke($"Se detuvo la captura de audio: {e.Exception.Message}");
        }
    }

    private async Task TranscribeUtteranceAsync(
        byte[] audio,
        WaveFormat sourceFormat,
        CancellationToken cancellationToken)
    {
        var lockTaken = false;
        try
        {
            await _transcriptionLock.WaitAsync(cancellationToken);
            lockTaken = true;
            StatusChanged?.Invoke("Transcribiendo la conversación localmente...");
            var waveData = ConvertToWhisperWave(audio, sourceFormat);
            using var waveStream = new MemoryStream(waveData, writable: false);
            var transcript = new StringBuilder();
            var processor = _whisperProcessor
                ?? throw new ObjectDisposedException(nameof(LocalConversationAudio));
            await foreach (var segment in processor.ProcessAsync(waveStream, cancellationToken))
            {
                transcript.Append(segment.Text);
            }

            var text = transcript.ToString().Trim();
            if (text.Length > 1)
            {
                TranscriptReady?.Invoke(text);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ErrorOccurred?.Invoke($"No se pudo transcribir la llamada: {exception.Message}");
        }
        finally
        {
            if (lockTaken)
            {
                _transcriptionLock.Release();
            }
        }
    }

    private static byte[] ConvertToWhisperWave(byte[] audio, WaveFormat sourceFormat)
    {
        using var inputStream = new MemoryStream(audio, writable: false);
        using var rawStream = new RawSourceWaveStream(inputStream, sourceFormat);
        ISampleProvider provider = rawStream.ToSampleProvider();
        if (sourceFormat.Channels == 2)
        {
            provider = new StereoToMonoSampleProvider(provider);
        }
        else if (sourceFormat.Channels != 1)
        {
            throw new NotSupportedException(
                $"Whisper no admite directamente audio de {sourceFormat.Channels} canales.");
        }

        if (provider.WaveFormat.SampleRate != 16000)
        {
            provider = new WdlResamplingSampleProvider(provider, 16000);
        }

        var pcm = new SampleToWaveProvider16(provider);
        using var outputStream = new MemoryStream();
        using (var writer = new WaveFileWriter(outputStream, pcm.WaveFormat))
        {
            var buffer = new byte[8192];
            int bytesRead;
            while ((bytesRead = pcm.Read(buffer, 0, buffer.Length)) > 0)
            {
                writer.Write(buffer, 0, bytesRead);
            }
        }

        return outputStream.ToArray();
    }

    private static float CalculateRms(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        var sampleSize = format.BitsPerSample / 8;
        if (sampleSize is < 1 or > 4)
        {
            throw new NotSupportedException(
                $"Formato de audio no compatible: {format.BitsPerSample} bits por muestra.");
        }

        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                      format is WaveFormatExtensible extensible &&
                      extensible.SubFormat == IeeeFloatSubFormat;
        double sumSquares = 0;
        var sampleCount = 0;
        for (var offset = 0; offset + sampleSize <= bytesRecorded; offset += sampleSize)
        {
            var sample = sampleSize switch
            {
                1 => (buffer[offset] - 128) / 128f,
                2 => BitConverter.ToInt16(buffer, offset) / 32768f,
                3 => ReadPcm24(buffer, offset),
                4 when isFloat => BitConverter.ToSingle(buffer, offset),
                4 => BitConverter.ToInt32(buffer, offset) / 2147483648f,
                _ => 0f
            };

            sumSquares += sample * sample;
            sampleCount++;
        }

        return sampleCount == 0
            ? 0
            : (float)Math.Sqrt(sumSquares / sampleCount);
    }

    private static float ReadPcm24(byte[] buffer, int offset)
    {
        var value = buffer[offset] |
                    buffer[offset + 1] << 8 |
                    buffer[offset + 2] << 16;
        if ((value & 0x800000) != 0)
        {
            value |= unchecked((int)0xFF000000);
        }

        return value / 8388608f;
    }

    private void ResetUtterance()
    {
        _utteranceBuffer.SetLength(0);
        _speechDetected = false;
        _speechDuration = TimeSpan.Zero;
        _lastSpeechAt = DateTime.MinValue;
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        StopCapture();
        _transcriptionLock.Wait();
        try
        {
            _whisperProcessor?.Dispose();
            _whisperFactory?.Dispose();
            _whisperProcessor = null;
            _whisperFactory = null;
            _utteranceBuffer.Dispose();
            _lifetime.Dispose();
        }
        finally
        {
            _transcriptionLock.Release();
            _transcriptionLock.Dispose();
        }
    }
}
