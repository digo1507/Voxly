using System.Collections.ObjectModel;
using System.IO;
using System.Speech.Synthesis;
using System.Text.RegularExpressions;
using EdgeTtsSharp;
using EdgeTtsSharp.Structures;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TextToMic;

using EdgeTtsVoice = EdgeTtsSharp.Structures.Voice;

public partial class MainWindow : System.Windows.Window
{
    private const int OutputSampleRate = 24000;
    private List<WasapiOut> _activePlayers = [];
    private CancellationTokenSource? _generationCancellation;
    private bool _cableDetected;
    private bool _stopRequested;
    private bool _speechInProgress;

    public ObservableCollection<SoundEffectChoice> SoundEffects { get; } = [];
    private ObservableCollection<VoiceChoice> VoiceChoices { get; } = [];
    private readonly string[] _defaultQuickPhrases =
    [
        "Sí",
        "No",
        "Dame un minuto",
        "No puedo hablar",
        "Te escucho",
        "Gracias"
    ];

    public MainWindow()
    {
        InitializeComponent();
        EffectsListBox.ItemsSource = SoundEffects;
        EffectTagChipsPanel.ItemsSource = SoundEffects;
        LoadQuickPhrases();
        UpdateCharacterCount();
        UpdateMonitorVolumeLabel();
        LoadVoices();
        LoadOutputDevices();
    }

    private void LoadVoices()
    {
        using var synthesizer = new SpeechSynthesizer();
        var localVoices = synthesizer.GetInstalledVoices()
            .Where(voice => voice.Enabled)
            .Select(voice => new VoiceChoice(
                $"Local (rápida) · {voice.VoiceInfo.Name}",
                voice.VoiceInfo.Culture.Name,
                voice.VoiceInfo.Name,
                null))
            .ToList();

        foreach (var voice in localVoices)
        {
            VoiceChoices.Add(voice);
        }

        VoiceComboBox.ItemsSource = VoiceChoices;
        VoiceComboBox.SelectedItem = localVoices.FirstOrDefault(voice =>
            voice.Culture.StartsWith("es", StringComparison.OrdinalIgnoreCase))
            ?? localVoices.FirstOrDefault();
        SpeakButton.IsEnabled = localVoices.Count > 0;

        StatusTextBlock.Text = "Cargando voces Edge Neural...";
        _ = LoadEdgeVoicesAsync();
    }

    private void LoadQuickPhrases()
    {
        foreach (var phrase in _defaultQuickPhrases)
        {
            AddQuickPhraseChip(phrase);
        }

        var addButton = new Button
        {
            Content = "＋ Agregar",
            Style = (Style)FindResource("ChipButton"),
            Margin = new System.Windows.Thickness(0, 0, 6, 6)
        };
        addButton.Click += AddQuickPhraseButton_Click;
        QuickPhrasePanel.Children.Add(addButton);
    }

    private void AddQuickPhraseChip(string phrase)
    {
        var button = new Button
        {
            Content = phrase,
            Tag = phrase,
            Style = (Style)FindResource("ChipButton"),
            Margin = new System.Windows.Thickness(0, 0, 6, 6)
        };
        button.Click += QuickPhraseButton_Click;

        var addButton = QuickPhrasePanel.Children
            .OfType<Button>()
            .LastOrDefault(button => button.Content?.ToString() == "＋ Agregar");
        var insertIndex = addButton is null
            ? QuickPhrasePanel.Children.Count
            : QuickPhrasePanel.Children.IndexOf(addButton);
        QuickPhrasePanel.Children.Insert(insertIndex, button);
    }

    private void AddQuickPhraseButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var phrase = MessageTextBox.SelectedText.Trim();
        if (phrase.Length == 0)
        {
            phrase = MessageTextBox.Text.Trim();
        }

        if (phrase.Length == 0)
        {
            StatusTextBlock.Text = "Escribe o selecciona una frase antes de agregarla.";
            MessageTextBox.Focus();
            return;
        }

        var duplicate = QuickPhrasePanel.Children
            .OfType<Button>()
            .Any(button => string.Equals(
                button.Tag?.ToString(),
                phrase,
                StringComparison.OrdinalIgnoreCase));
        if (duplicate)
        {
            StatusTextBlock.Text = "Esa frase ya está en la lista.";
            return;
        }

        AddQuickPhraseChip(phrase);
        StatusTextBlock.Text = "Frase rápida agregada.";
    }

    private void QuickPhraseButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is Button { Tag: string phrase })
        {
            AppendToMessage(phrase);
        }
    }

    private void InsertEffectTagButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SoundEffectChoice effect })
        {
            AppendToMessage(effect.Tag);
        }
    }

    private void AppendToMessage(string insertion)
    {
        var currentText = MessageTextBox.Text.TrimEnd();
        var separator = currentText.Length == 0 ? string.Empty : " ";
        MessageTextBox.Text = currentText + separator + insertion;
        MessageTextBox.CaretIndex = MessageTextBox.Text.Length;
        MessageTextBox.Focus();
    }

    private void MessageTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateCharacterCount();
    }

    private void MessageTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
        {
            var caretIndex = MessageTextBox.SelectionStart;
            MessageTextBox.SelectedText = Environment.NewLine;
            MessageTextBox.CaretIndex = caretIndex + Environment.NewLine.Length;
            return;
        }

        SpeakButton_Click(SpeakButton, new System.Windows.RoutedEventArgs());
    }

    private void UpdateCharacterCount()
    {
        if (MessageTextBox is null || CharacterCountTextBlock is null)
        {
            return;
        }

        var count = MessageTextBox.Text.Length;
        CharacterCountTextBlock.Text = $"{count} {(count == 1 ? "carácter" : "caracteres")}";
    }

    private void MonitorVolumeSlider_ValueChanged(
        object sender,
        System.Windows.RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateMonitorVolumeLabel();
    }

    private void UpdateMonitorVolumeLabel()
    {
        if (MonitorVolumeSlider is not null && MonitorVolumeTextBlock is not null)
        {
            MonitorVolumeTextBlock.Text = $"{(int)MonitorVolumeSlider.Value}%";
        }
    }

    private async Task LoadEdgeVoicesAsync()
    {
        try
        {
            var voices = (await EdgeTts.GetVoices())
                .OrderBy(voice => voice.FriendlyName)
                .ToList();

            foreach (var voice in voices)
            {
                VoiceChoices.Add(new VoiceChoice(
                    $"Edge Neural · {voice.FriendlyName}",
                    voice.Locale,
                    null,
                    voice));
            }

            if (VoiceComboBox.SelectedItem is null)
            {
                VoiceComboBox.SelectedItem = VoiceChoices.FirstOrDefault(voice =>
                    voice.EdgeVoice?.Locale.StartsWith("es-", StringComparison.OrdinalIgnoreCase) == true)
                    ?? VoiceChoices.FirstOrDefault();
            }

            if (VoiceChoices.Count == 0)
            {
                SpeakButton.IsEnabled = false;
                StatusTextBlock.Text = "No hay voces locales ni voces Edge TTS disponibles.";
            }
            else
            {
                SpeakButton.IsEnabled =
                    _cableDetected && DeviceComboBox.Items.Count > 0;
            }

            if (!string.IsNullOrWhiteSpace(StatusTextBlock.Text) &&
                     StatusTextBlock.Text.StartsWith("Cargando voces", StringComparison.Ordinal))
            {
                StatusTextBlock.Text = "Voces listas. Las voces locales generan más rápido.";
            }
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = VoiceChoices.Count > 0
                ? $"No se cargaron las voces Edge TTS; puedes usar las locales. {exception.Message}"
                : $"No se pudieron cargar voces. {exception.Message}";
            if (VoiceChoices.Count == 0)
            {
                SpeakButton.IsEnabled = false;
            }
        }
    }

    private void LoadOutputDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator
            .EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
            .Select(device =>
            {
                var choice = new OutputDeviceChoice(device.ID, device.FriendlyName);
                device.Dispose();
                return choice;
            })
            .ToList();

        DeviceComboBox.ItemsSource = devices;
        DeviceComboBox.SelectedItem = devices.FirstOrDefault(device =>
            device.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault();

        _cableDetected = devices.Any(device =>
            device.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
        CableStatusDot.Fill = _cableDetected ? Brushes.MediumSeaGreen : Brushes.IndianRed;
        CableStatusTextBlock.Text = _cableDetected
            ? "CONECTADO A VB-CABLE"
            : "VB-CABLE NO DETECTADO";
        SpeakButton.IsEnabled =
            _cableDetected && devices.Count > 0 && VoiceComboBox.Items.Count > 0;

        var monitorDevices = devices
            .Where(device => !device.Name.Contains("CABLE", StringComparison.OrdinalIgnoreCase))
            .ToList();
        MonitorDeviceComboBox.ItemsSource = monitorDevices;
        using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var defaultDeviceId = defaultDevice.ID;
        MonitorDeviceComboBox.SelectedItem = monitorDevices.FirstOrDefault(device =>
            device.Id == defaultDeviceId)
            ?? monitorDevices.FirstOrDefault();

        if (monitorDevices.Count == 0)
        {
            MonitorCheckBox.IsChecked = false;
            MonitorCheckBox.IsEnabled = false;
            MonitorDeviceComboBox.IsEnabled = false;
        }

        if (devices.Count == 0)
        {
            SpeakButton.IsEnabled = false;
            StatusTextBlock.Text = "Windows no encontró dispositivos de salida de audio activos.";
        }
        else if (!_cableDetected)
        {
            StatusTextBlock.Text =
                "No se encontró VB-CABLE. Instálalo para enviar el audio a las llamadas.";
        }
        else
        {
            StatusTextBlock.Text =
                "Listo. La voz Edge TTS necesita internet y envía el texto a Microsoft.";
        }
    }

    private void MainWindow_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!_cableDetected)
        {
            System.Windows.MessageBox.Show(
                this,
                "Voxly necesita VB-CABLE para enviar audio a una llamada.\n\n" +
                "Instálalo desde https://vb-audio.com/Cable/, reinicia Windows y vuelve a abrir Voxly.",
                "Falta instalar VB-CABLE",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }
    }

    private async void SpeakButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!_cableDetected)
        {
            StatusTextBlock.Text = "Instala VB-CABLE y vuelve a abrir Voxly para enviar audio.";
            return;
        }

        var text = MessageTextBox.Text.Trim();
        if (text.Length == 0)
        {
            StatusTextBlock.Text = "Escribe un mensaje antes de iniciar la lectura.";
            MessageTextBox.Focus();
            return;
        }

        if (VoiceComboBox.SelectedItem is not VoiceChoice voice ||
            DeviceComboBox.SelectedItem is not OutputDeviceChoice output)
        {
            StatusTextBlock.Text = "Selecciona una voz y un dispositivo de salida.";
            return;
        }

        var outputs = new List<PlaybackOutput> { new(output, 1f) };
        if (MonitorCheckBox.IsChecked == true)
        {
            if (MonitorDeviceComboBox.SelectedItem is not OutputDeviceChoice monitor)
            {
                StatusTextBlock.Text = "Selecciona tus altavoces/auriculares para escucharlo.";
                return;
            }

            outputs.Add(new PlaybackOutput(
                monitor,
                (float)(MonitorVolumeSlider.Value / 100)));
        }

        _stopRequested = false;
        _speechInProgress = true;
        _generationCancellation = new CancellationTokenSource();
        var cancellationToken = _generationCancellation.Token;
        var effects = SoundEffects.ToList();
        SpeakButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        StatusTextBlock.Text = "Preparando el primer fragmento de voz...";

        try
        {
        await PlayMessageProgressivelyAsync(text, voice, effects, outputs, cancellationToken);
            StatusTextBlock.Text = _stopRequested ? "Lectura detenida." : "Lectura terminada.";
        }
        catch (OperationCanceledException) when (_stopRequested)
        {
            StatusTextBlock.Text = "Lectura detenida.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = "No se pudo generar o reproducir el mensaje.";
            System.Windows.MessageBox.Show(
                $"Ocurrió un error al generar o reproducir el audio:\n\n{exception.Message}",
                "Error de audio",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
        finally
        {
            _generationCancellation?.Dispose();
            _generationCancellation = null;
            _activePlayers = [];
            _speechInProgress = false;
            SpeakButton.IsEnabled = true;
            StopButton.IsEnabled = false;
        }
    }

    private async Task PlayMessageProgressivelyAsync(
        string text,
        VoiceChoice voice,
        IReadOnlyList<SoundEffectChoice> effects,
        IReadOnlyList<PlaybackOutput> outputs,
        CancellationToken cancellationToken)
    {
        var parts = SplitForPlayback(ParseMessage(text, effects));
        if (parts.Count == 0)
        {
            throw new InvalidDataException("El mensaje no contiene texto ni efectos configurados.");
        }

        Task<byte[]>? pendingAudio = null;
        try
        {
            pendingAudio = CreatePartWaveAsync(parts[0], voice, cancellationToken);
            for (var index = 0; index < parts.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var waveData = await (pendingAudio
                    ?? throw new InvalidOperationException("No se preparó el siguiente fragmento."));
                pendingAudio = null;
                if (index + 1 < parts.Count)
                {
                    pendingAudio = CreatePartWaveAsync(parts[index + 1], voice, cancellationToken);
                }

                StatusTextBlock.Text = $"Reproduciendo fragmento {index + 1} de {parts.Count}...";
                await PlayWaveAsync(waveData, outputs);
            }
        }
        finally
        {
            if (pendingAudio is not null)
            {
                try
                {
                    await pendingAudio;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                }
            }
        }
    }

    private static async Task<byte[]> CreatePartWaveAsync(
        MessagePart part,
        VoiceChoice voice,
        CancellationToken cancellationToken)
    {
        return await Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (part.Effect is not null)
            {
                using var effectReader = new AudioFileReader(part.Effect.FilePath);
                return CreateWaveData(ToOutputProvider(effectReader));
            }

            if (voice.EdgeVoice is null)
            {
                if (voice.WindowsVoiceName is null)
                {
                    throw new InvalidOperationException("La voz seleccionada no tiene un motor válido.");
                }

                var speechWave = CreateWindowsSpeechWave(part.Text!, voice.WindowsVoiceName);
                using var speechStream = new MemoryStream(speechWave);
                using var speechReader = new WaveFileReader(speechStream);
                return CreateWaveData(ToOutputProvider(speechReader));
            }

            using var audio = EdgeTts.GetAudioStream(
                voice.EdgeVoice,
                part.Text!,
                null,
                cancellationToken);
            using var audioData = new MemoryStream();
            await audio.CopyToAsync(audioData, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            using var mp3Stream = new MemoryStream(audioData.ToArray());
            using var mp3Reader = new Mp3FileReader(mp3Stream);
            return CreateWaveData(ToOutputProvider(mp3Reader));
        }, cancellationToken);
    }

    private static byte[] CreateWindowsSpeechWave(string text, string voiceName)
    {
        using var synthesizer = new SpeechSynthesizer();
        synthesizer.SelectVoice(voiceName);
        using var audio = new MemoryStream();
        synthesizer.SetOutputToWaveStream(audio);
        synthesizer.Speak(text);
        return audio.ToArray();
    }

    private static byte[] CreateWaveData(ISampleProvider provider)
    {
        var pcm = new SampleToWaveProvider16(provider);
        using var waveData = new MemoryStream();
        using (var writer = new WaveFileWriter(waveData, pcm.WaveFormat))
        {
            var buffer = new byte[16384];
            int bytesRead;
            while ((bytesRead = pcm.Read(buffer, 0, buffer.Length)) > 0)
            {
                writer.Write(buffer, 0, bytesRead);
            }
        }

        return waveData.ToArray();
    }

    private static List<MessagePart> SplitForPlayback(IReadOnlyList<MessagePart> parts)
    {
        const int maxChunkLength = 350;
        var result = new List<MessagePart>();

        foreach (var part in parts)
        {
            if (part.Effect is not null)
            {
                result.Add(part);
                continue;
            }

            if (string.IsNullOrWhiteSpace(part.Text))
            {
                continue;
            }

            if (part.Text.Length <= maxChunkLength)
            {
                result.Add(part);
                continue;
            }

            var remaining = part.Text;
            while (remaining.Length > maxChunkLength)
            {
                var splitAt = -1;
                for (var index = maxChunkLength - 1; index >= maxChunkLength / 2; index--)
                {
                    if (remaining[index] is '.' or '!' or '?' or '\n')
                    {
                        splitAt = index + 1;
                        break;
                    }
                }

                var endedAtSentence = splitAt > 0;
                if (!endedAtSentence)
                {
                    splitAt = remaining.LastIndexOf(' ', maxChunkLength - 1, maxChunkLength);
                    if (splitAt <= 0)
                    {
                        splitAt = maxChunkLength;
                    }
                }

                var chunk = remaining[..splitAt].Trim();
                if (!endedAtSentence && chunk.Length > 0)
                {
                    chunk += ",";
                }

                if (chunk.Length > 0)
                {
                    result.Add(new MessagePart(chunk, null));
                }

                remaining = remaining[splitAt..].TrimStart();
            }

            if (!string.IsNullOrWhiteSpace(remaining))
            {
                result.Add(new MessagePart(remaining, null));
            }
        }

        return result;
    }

    private static ISampleProvider ToOutputProvider(WaveStream reader)
    {
        ISampleProvider provider = reader.ToSampleProvider();
        if (reader.WaveFormat.Channels == 2)
        {
            provider = new StereoToMonoSampleProvider(provider);
        }
        else if (reader.WaveFormat.Channels != 1)
        {
            throw new NotSupportedException("Los efectos deben tener audio mono o estéreo.");
        }

        return provider.WaveFormat.SampleRate == OutputSampleRate
            ? provider
            : new WdlResamplingSampleProvider(provider, OutputSampleRate);
    }

    private static List<MessagePart> ParseMessage(
        string text,
        IReadOnlyList<SoundEffectChoice> effects)
    {
        if (effects.Count == 0)
        {
            return [new MessagePart(text, null)];
        }

        var effectByTag = effects.ToDictionary(
            effect => effect.Tag,
            StringComparer.OrdinalIgnoreCase);
        var alternatives = string.Join(
            "|",
            effects
                .OrderByDescending(effect => effect.Tag.Length)
                .Select(effect => Regex.Escape(effect.Tag)));
        var matches = Regex.Matches(
            text,
            $"(?:{alternatives})(?![\\p{{L}}\\p{{N}}_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var parts = new List<MessagePart>();
        var previousIndex = 0;

        foreach (Match match in matches)
        {
            if (match.Index > previousIndex)
            {
                parts.Add(new MessagePart(text[previousIndex..match.Index], null));
            }

            parts.Add(new MessagePart(
                null,
                effectByTag[match.Value]));
            previousIndex = match.Index + match.Length;
        }

        if (previousIndex < text.Length)
        {
            parts.Add(new MessagePart(text[previousIndex..], null));
        }

        return parts;
    }

    private async Task PlayWaveAsync(byte[] waveData, IReadOnlyList<PlaybackOutput> outputs)
    {
        using var enumerator = new MMDeviceEnumerator();
        var streams = new List<MemoryStream>();
        var readers = new List<WaveFileReader>();
        var players = new List<WasapiOut>();
        var completions = new List<TaskCompletionSource<StoppedEventArgs>>();

        try
        {
            foreach (var output in outputs)
            {
                var device = enumerator.GetDevice(output.Device.Id);
                var stream = new MemoryStream(waveData);
                var reader = new WaveFileReader(stream);
                var player = new WasapiOut(device, AudioClientShareMode.Shared, true, 100);
                device.Dispose();

                var completion = new TaskCompletionSource<StoppedEventArgs>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                player.PlaybackStopped += (_, args) => completion.TrySetResult(args);
                ISampleProvider sampleProvider = reader.ToSampleProvider();
                if (output.Volume < 1f)
                {
                    sampleProvider = new VolumeSampleProvider(sampleProvider)
                    {
                        Volume = output.Volume
                    };
                }

                player.Init(new SampleToWaveProvider16(sampleProvider));

                streams.Add(stream);
                readers.Add(reader);
                players.Add(player);
                completions.Add(completion);
            }

            _activePlayers = players;
            foreach (var player in players)
            {
                player.Play();
            }

            var results = await Task.WhenAll(completions.Select(completion => completion.Task));
            var playbackError = results.FirstOrDefault(result => result.Exception is not null)?.Exception;
            if (playbackError is not null)
            {
                throw playbackError;
            }
        }
        finally
        {
            _activePlayers = [];
            foreach (var player in players)
            {
                player.Dispose();
            }

            foreach (var reader in readers)
            {
                reader.Dispose();
            }

            foreach (var stream in streams)
            {
                stream.Dispose();
            }
        }
    }

    private void AddEffectButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var tag = EffectTagTextBox.Text.Trim();
        if (!Regex.IsMatch(tag, @"^#[\p{L}\p{N}_-]+$"))
        {
            StatusTextBlock.Text = "La etiqueta debe empezar por # y no llevar espacios, por ejemplo #risa.";
            EffectTagTextBox.Focus();
            return;
        }

        if (SoundEffects.Any(effect =>
                string.Equals(effect.Tag, tag, StringComparison.OrdinalIgnoreCase)))
        {
            StatusTextBlock.Text = "Esa etiqueta ya tiene un sonido asociado.";
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Selecciona un efecto de sonido",
            Filter = "Audio WAV o MP3 (*.wav;*.mp3)|*.wav;*.mp3",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            using var reader = new AudioFileReader(dialog.FileName);
            SoundEffects.Add(new SoundEffectChoice(tag, dialog.FileName, reader.TotalTime));
            StatusTextBlock.Text = $"Sonido asociado a {tag}. Escribe esa etiqueta en el mensaje.";
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show(
                $"No se pudo abrir el archivo de audio:\n\n{exception.Message}",
                "Error de efecto",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    private async void PreviewEffectButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SoundEffectChoice effect })
        {
            return;
        }

        if (_speechInProgress)
        {
            StatusTextBlock.Text = "Espera a que termine la reproducción actual.";
            return;
        }

        if (MonitorDeviceComboBox.SelectedItem is not OutputDeviceChoice monitor)
        {
            StatusTextBlock.Text = "Selecciona unos altavoces o auriculares para previsualizar.";
            return;
        }

        _stopRequested = false;
        _speechInProgress = true;
        SpeakButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        StatusTextBlock.Text = $"Previsualizando {effect.Tag}...";

        try
        {
            var waveData = await Task.Run(() =>
            {
                using var reader = new AudioFileReader(effect.FilePath);
                return CreateWaveData(ToOutputProvider(reader));
            });
            await PlayWaveAsync(
                waveData,
                [new PlaybackOutput(monitor, (float)(MonitorVolumeSlider.Value / 100))]);
            StatusTextBlock.Text = _stopRequested ? "Previsualización detenida." : "Previsualización terminada.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = "No se pudo previsualizar el efecto.";
            System.Windows.MessageBox.Show(
                $"No se pudo reproducir el efecto:\n\n{exception.Message}",
                "Error de efecto",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
        finally
        {
            _activePlayers = [];
            _speechInProgress = false;
            SpeakButton.IsEnabled = true;
            StopButton.IsEnabled = false;
        }
    }

    private void RemoveEffectButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (EffectsListBox.SelectedItem is SoundEffectChoice effect)
        {
            SoundEffects.Remove(effect);
            StatusTextBlock.Text = $"Se quitó el sonido {effect.Tag}.";
        }
    }

    private void RemoveEffectItemButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SoundEffectChoice effect })
        {
            SoundEffects.Remove(effect);
            StatusTextBlock.Text = $"Se quitó el sonido {effect.Tag}.";
        }
    }

    private void StopButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        _stopRequested = true;
        _generationCancellation?.Cancel();
        foreach (var player in _activePlayers)
        {
            player.Stop();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _generationCancellation?.Cancel();
        foreach (var player in _activePlayers)
        {
            player.Stop();
        }
        base.OnClosed(e);
    }

    private sealed record VoiceChoice(
        string DisplayName,
        string Culture,
        string? WindowsVoiceName,
        EdgeTtsVoice? EdgeVoice);

    private sealed record MessagePart(string? Text, SoundEffectChoice? Effect);

    private sealed record OutputDeviceChoice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record PlaybackOutput(OutputDeviceChoice Device, float Volume);

    public sealed record SoundEffectChoice(string Tag, string FilePath, TimeSpan Duration)
    {
        public string DisplayName => $"{Tag} — {Path.GetFileName(FilePath)}";
        public string FileName => Path.GetFileName(FilePath);
        public string DurationLabel => $"{(int)Duration.TotalMinutes}:{Duration.Seconds:00}";
    }
}
