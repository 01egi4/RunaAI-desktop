using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RunaAI.Desktop.Services;

public sealed class CloudTranscriber
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<TranscriptionResult> TranscribeAsync(
        string audioPath,
        SpeechModel model,
        AppSettings settings,
        Action<TranscriptionProgress> report,
        CancellationToken cancellationToken)
    {
        var providerId = model.ProviderId ?? throw new ArgumentException("The selected engine is not a cloud provider.", nameof(model));
        var apiKey = settings.GetApiKey(providerId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException($"Add your {model.ProviderName} API key in Settings before using this engine.");
        }

        report(new TranscriptionProgress(TranscriptionStage.PreparingAudio, 0, ""));
        string text;
        string? warning = null;
        if (model.IsStreaming)
        {
            var samples = await Task.Run(
                () => AudioTools.DecodeToSpeechSamples(audioPath, cancellationToken), cancellationToken);
            text = await TranscribeStreamAsync(samples, model, apiKey, settings, report, cancellationToken);
        }
        else
        {
            report(new TranscriptionProgress(TranscriptionStage.WaitingForProvider, 0, ""));
            if (model.Kind == EngineKind.GeminiBatch)
            {
                var result = await GeminiBatchAsync(audioPath, model, apiKey, report, cancellationToken);
                text = result.Text;
                warning = result.Warning;
            }
            else
            {
                text = await TranscribeBatchAsync(audioPath, model, apiKey, settings, report, cancellationToken);
            }
        }

        var normalized = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        report(new TranscriptionProgress(TranscriptionStage.Transcribing, 1, normalized));
        return new TranscriptionResult(normalized, 0, warning);
    }

    private static Task<string> TranscribeBatchAsync(
        string audioPath,
        SpeechModel model,
        string apiKey,
        AppSettings settings,
        Action<TranscriptionProgress> report,
        CancellationToken cancellationToken) =>
        model.Kind switch
        {
            EngineKind.ElevenLabsBatch => ElevenLabsBatchAsync(audioPath, model, apiKey, report, cancellationToken),
            EngineKind.MicrosoftMaiBatch => MicrosoftMaiBatchAsync(audioPath, model, apiKey, settings, report, cancellationToken),
            EngineKind.OpenAiBatch or EngineKind.OpenAiWhisper => OpenAiBatchAsync(audioPath, model, apiKey, report, cancellationToken),
            EngineKind.AssemblyAiBatch => AssemblyAiBatchAsync(audioPath, model, apiKey, report, cancellationToken),
            _ => throw new NotSupportedException($"{model.ShortName} does not have a batch transcription endpoint."),
        };

    private static async Task<string> ElevenLabsBatchAsync(
        string audioPath, SpeechModel model, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        AddAudioFile(form, audioPath);
        form.Add(new StringContent(model.ApiModelId!), "model_id");
        form.Add(new StringContent("lav"), "language_code");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.elevenlabs.io/v1/speech-to-text")
        {
            Content = form,
        };
        request.Headers.TryAddWithoutValidation("xi-api-key", apiKey);
        report(new TranscriptionProgress(TranscriptionStage.WaitingForProvider, 0, ""));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var root = await ReadJsonAsync(response, apiKey, "ElevenLabs", ct);
        return root["text"]?.GetValue<string>() ?? "";
    }

    private static async Task<string> MicrosoftMaiBatchAsync(
        string audioPath, SpeechModel model, string apiKey, AppSettings settings,
        Action<TranscriptionProgress> report, CancellationToken ct)
    {
        if (!TryGetHttpsEndpoint(settings.MicrosoftSpeechEndpoint, out var speechEndpoint))
        {
            throw new InvalidOperationException(
                "Set the HTTPS endpoint of your Azure Speech resource in Settings (for example, https://resource.cognitiveservices.azure.com).");
        }

        var samples = await Task.Run(() => AudioTools.DecodeToSpeechSamples(audioPath, ct), ct);
        var wav = CreatePcmWav(samples);
        using var form = new MultipartFormDataContent();
        var audioContent = new ByteArrayContent(wav);
        audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audioContent, "audio", "recording.wav");
        var definition = new StringContent(JsonSerializer.Serialize(new
        {
            locales = new[] { "lv" },
            enhancedMode = new
            {
                enabled = true,
                model = model.ApiModelId,
            },
        }, JsonOptions), Encoding.UTF8, "application/json");
        form.Add(definition, "definition");
        speechEndpoint.Path = "/speechtotext/transcriptions:transcribe";
        speechEndpoint.Query = "api-version=2025-10-15";
        var url = speechEndpoint.Uri;
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", apiKey);
        report(new TranscriptionProgress(TranscriptionStage.WaitingForProvider, 0, ""));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var root = await ReadJsonAsync(response, apiKey, "Microsoft Speech", ct);
        if (root["combinedPhrases"] is JsonArray phrases)
        {
            return string.Join(" ", phrases.Select(phrase => phrase?["text"]?.GetValue<string>())
                .Where(text => !string.IsNullOrWhiteSpace(text)));
        }
        return root["text"]?.GetValue<string>() ?? "";
    }

    private static async Task<(string Text, string? Warning)> GeminiBatchAsync(
        string audioPath, SpeechModel model, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct)
    {
        var uploadedFile = await UploadGeminiFileAsync(audioPath, apiKey, ct);
        var mimeType = GetMimeType(audioPath);
        string text;
        string? warning;
        try
        {
            var payload = new
            {
                model = "models/" + model.ApiModelId,
                input = new[]
                {
                    new { type = "audio", uri = uploadedFile.Uri, mime_type = mimeType },
                },
                generation_config = new
                {
                    transcription_config = new { language_codes = new[] { "lv-LV" } },
                },
            };
            using var request = new HttpRequestMessage(
                HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/interactions")
            {
                Content = JsonContent.Create(payload, options: JsonOptions),
            };
            request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
            request.Headers.TryAddWithoutValidation("Api-Revision", "2026-05-20");
            report(new TranscriptionProgress(TranscriptionStage.WaitingForProvider, 0, ""));
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var root = await ReadJsonAsync(response, apiKey, "Google Gemini", ct);
            text = string.Join(" ", (root["outputs"] as JsonArray ?? [])
                .Where(output => output?["type"]?.GetValue<string>() == "text")
                .Select(output => output?["text"]?.GetValue<string>())
                .Where(output => !string.IsNullOrWhiteSpace(output)));
        }
        finally
        {
            warning = await DeleteGeminiFileAsync(uploadedFile.Name, apiKey);
        }

        return (text, warning);
    }

    private static async Task<string> OpenAiBatchAsync(
        string audioPath, SpeechModel model, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        AddAudioFile(form, audioPath);
        form.Add(new StringContent(model.ApiModelId!), "model");
        form.Add(new StringContent("lv"), "language");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/transcriptions")
        {
            Content = form,
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        report(new TranscriptionProgress(TranscriptionStage.WaitingForProvider, 0, ""));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var root = await ReadJsonAsync(response, apiKey, "OpenAI", ct);
        return root["text"]?.GetValue<string>() ?? "";
    }

    private static async Task<string> AssemblyAiBatchAsync(
        string audioPath, SpeechModel model, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct)
    {
        var uploadContent = new StreamContent(new FileStream(
            audioPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true));
        uploadContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var upload = new HttpRequestMessage(HttpMethod.Post, "https://api.assemblyai.com/v2/upload")
        {
            Content = uploadContent,
        };
        upload.Headers.TryAddWithoutValidation("Authorization", apiKey);
        using var uploadResponse = await Http.SendAsync(upload, HttpCompletionOption.ResponseHeadersRead, ct);
        var uploaded = await ReadJsonAsync(uploadResponse, apiKey, "AssemblyAI upload", ct);
        var audioUrl = uploaded["upload_url"]?.GetValue<string>()
            ?? throw new InvalidDataException("AssemblyAI did not return an upload URL.");

        using var submit = new HttpRequestMessage(HttpMethod.Post, "https://api.assemblyai.com/v2/transcript")
        {
            Content = JsonContent.Create(new
            {
                audio_url = audioUrl,
                language_code = "lv",
                speech_models = new[] { model.ApiModelId },
            }, options: JsonOptions),
        };
        submit.Headers.TryAddWithoutValidation("Authorization", apiKey);
        using var submitResponse = await Http.SendAsync(submit, HttpCompletionOption.ResponseHeadersRead, ct);
        var submitted = await ReadJsonAsync(submitResponse, apiKey, "AssemblyAI", ct);
        var transcriptId = submitted["id"]?.GetValue<string>()
            ?? throw new InvalidDataException("AssemblyAI did not return a transcription ID.");
        var endpoint = $"https://api.assemblyai.com/v2/transcript/{Uri.EscapeDataString(transcriptId)}";

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                using var poll = new HttpRequestMessage(HttpMethod.Get, endpoint);
                poll.Headers.TryAddWithoutValidation("Authorization", apiKey);
                using var pollResponse = await Http.SendAsync(poll, HttpCompletionOption.ResponseHeadersRead, ct);
                var result = await ReadJsonAsync(pollResponse, apiKey, "AssemblyAI", ct);
                switch (result["status"]?.GetValue<string>())
                {
                    case "completed":
                        report(new TranscriptionProgress(TranscriptionStage.Transcribing, 0.95,
                            result["text"]?.GetValue<string>() ?? ""));
                        return result["text"]?.GetValue<string>() ?? "";
                    case "error":
                        throw new InvalidOperationException(
                            Redact(result["error"]?.GetValue<string>() ?? "AssemblyAI transcription failed.", apiKey));
                    default:
                        report(new TranscriptionProgress(TranscriptionStage.WaitingForProvider, 0, ""));
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var delete = new HttpRequestMessage(HttpMethod.Delete, endpoint);
            delete.Headers.TryAddWithoutValidation("Authorization", apiKey);
            try
            {
                using var deleteResponse = await Http.SendAsync(delete, HttpCompletionOption.ResponseHeadersRead, cleanupTimeout.Token);
                if (!deleteResponse.IsSuccessStatusCode)
                    throw new InvalidOperationException(
                        "Transcription was cancelled locally, but AssemblyAI could not confirm deletion of the transcript and uploaded audio. The job or data may remain and incur charges.");
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                throw new InvalidOperationException(
                    "Transcription was cancelled locally, but AssemblyAI could not confirm deletion of the transcript and uploaded audio. The job or data may remain and incur charges.",
                    exception);
            }
            throw;
        }
    }

    private static async Task<string> TranscribeStreamAsync(
        float[] samples, SpeechModel model, string apiKey, AppSettings settings,
        Action<TranscriptionProgress> report, CancellationToken ct) =>
        model.Kind switch
        {
            EngineKind.ElevenLabsLive => await ElevenLabsLiveAsync(samples, apiKey, report, ct),
            EngineKind.OpenAiLive => await OpenAiLiveAsync(samples, model, apiKey, report, ct),
            EngineKind.GeminiLive => await GeminiLiveAsync(samples, model, apiKey, report, ct),
            EngineKind.MicrosoftMaiLive => await MicrosoftMaiLiveAsync(samples, model, apiKey, settings, report, ct),
            _ => throw new NotSupportedException($"{model.ShortName} does not have a live transcription endpoint."),
        };

    private static Task<string> ElevenLabsLiveAsync(
        float[] samples, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct) =>
        RunWebSocketTranscriptionAsync(
            new Uri("wss://api.elevenlabs.io/v1/speech-to-text/realtime?model_id=scribe_v3_live&audio_format=pcm_16000&language_code=lav&commit_strategy=vad"),
            apiKey, "xi-api-key", samples, 16_000,
            socket => Task.CompletedTask,
            async (socket, pcm, isFinalChunk) =>
            {
                var json = JsonSerializer.Serialize(new
                {
                    message_type = "input_audio_chunk",
                    audio_base_64 = Convert.ToBase64String(pcm),
                    sample_rate = 16_000,
                    commit = isFinalChunk,
                }, JsonOptions);
                await SendTextAsync(socket, json, ct);
            },
            (root, state) =>
            {
                var messageType = root["message_type"]?.GetValue<string>();
                if (messageType == "session_started") state.Started.TrySetResult();
                if (messageType == "error") state.Error = root["message"]?.GetValue<string>() ?? "ElevenLabs live transcription failed.";
                var text = root["text"]?.GetValue<string>();
                if (messageType == "committed_transcript" && !string.IsNullOrWhiteSpace(text))
                {
                    state.Final.Append(text).Append(' ');
                    state.Interim = "";
                }
                else if (messageType == "partial_transcript")
                {
                    state.Interim = text ?? "";
                }
            },
            socket => Task.CompletedTask,
            report, ct);

    private static Task<string> OpenAiLiveAsync(
        float[] samples, SpeechModel model, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct)
    {
        var uri = new Uri("wss://api.openai.com/v1/realtime?intent=transcription");
        return RunWebSocketTranscriptionAsync(
            uri, apiKey, "Authorization", samples, 24_000,
            async socket =>
            {
                var setup = JsonSerializer.Serialize(new
                {
                    type = "session.update",
                    session = new
                    {
                        type = "transcription",
                        audio = new
                        {
                            input = new
                            {
                                format = new { type = "audio/pcm", rate = 24_000 },
                                transcription = new { model = model.ApiModelId, language = "lv" },
                                turn_detection = (object?)null,
                            },
                        },
                    },
                }, JsonOptions);
                await SendTextAsync(socket, setup, ct);
            },
            async (socket, pcm, _) =>
            {
                await SendTextAsync(socket, JsonSerializer.Serialize(new
                {
                    type = "input_audio_buffer.append",
                    audio = Convert.ToBase64String(pcm),
                }, JsonOptions), ct);
            },
            (root, state) =>
            {
                if (root["type"]?.GetValue<string>() == "session.updated") state.Started.TrySetResult();
                if (root["type"]?.GetValue<string>() == "error")
                    state.Error = root["error"]?["message"]?.GetValue<string>() ?? "OpenAI live transcription failed.";
                var type = root["type"]?.GetValue<string>();
                if (type is "conversation.item.input_audio_transcription.delta" or "conversation.item.input_audio_transcription.completed")
                {
                    var text = root["delta"]?.GetValue<string>() ?? root["transcript"]?.GetValue<string>() ?? "";
                    if (type.EndsWith(".completed", StringComparison.Ordinal))
                    {
                        state.Final.Append(text).Append(' ');
                        state.Interim = "";
                    }
                    else
                    {
                        state.Interim = text;
                    }
                }
            },
            async socket =>
            {
                await SendTextAsync(socket, JsonSerializer.Serialize(
                    new { type = "input_audio_buffer.commit" }, JsonOptions), ct);
            },
            report, ct);
    }

    private static Task<string> GeminiLiveAsync(
        float[] samples, SpeechModel model, string apiKey, Action<TranscriptionProgress> report, CancellationToken ct)
    {
        var uri = new Uri("wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");
        return RunWebSocketTranscriptionAsync(
            uri, apiKey, "x-goog-api-key", samples, 16_000,
            async socket =>
            {
                var setup = JsonSerializer.Serialize(new
                {
                    setup = new
                    {
                        model = "models/" + model.ApiModelId,
                        generationConfig = new { responseModalities = new[] { "TEXT" } },
                        inputAudioTranscription = new { languageCodes = new[] { "lv-LV" } },
                    },
                }, JsonOptions);
                await SendTextAsync(socket, setup, ct);
            },
            async (socket, pcm, _) =>
            {
                await SendTextAsync(socket, JsonSerializer.Serialize(new
                {
                    realtimeInput = new
                    {
                        audio = new { mimeType = "audio/pcm;rate=16000", data = Convert.ToBase64String(pcm) },
                    },
                }, JsonOptions), ct);
            },
            (root, state) =>
            {
                if (root["setupComplete"] is not null) state.Started.TrySetResult();
                var serverContent = root["serverContent"];
                var final = serverContent?["inputTranscription"]?["text"]?.GetValue<string>();
                var interim = serverContent?["interimInputTranscription"]?["text"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(final))
                {
                    state.Final.Append(final).Append(' ');
                    state.Interim = "";
                }
                else if (interim is not null) state.Interim = interim;
                if (root["error"] is JsonObject error)
                    state.Error = error["message"]?.GetValue<string>() ?? "Google Gemini live transcription failed.";
            },
            async socket =>
            {
                await SendTextAsync(socket, JsonSerializer.Serialize(
                    new { realtimeInput = new { audioStreamEnd = true } }, JsonOptions), ct);
            },
            report, ct);
    }

    private static Task<string> MicrosoftMaiLiveAsync(
        float[] samples, SpeechModel model, string apiKey, AppSettings settings,
        Action<TranscriptionProgress> report, CancellationToken ct)
    {
        if (!TryGetHttpsEndpoint(settings.MicrosoftVoiceLiveEndpoint, out var endpoint))
        {
            throw new InvalidOperationException("Set a valid HTTPS Azure Voice Live resource endpoint in Settings.");
        }

        var builder = new UriBuilder(endpoint.Uri)
        {
            Scheme = "wss",
            Path = "/voice-live/realtime",
            Query = "api-version=v1&intent=transcription",
        };
        return RunWebSocketTranscriptionAsync(
            builder.Uri, apiKey, "api-key", samples, 16_000,
            async socket =>
            {
                var setup = JsonSerializer.Serialize(new
                {
                    type = "session.update",
                    session = new
                    {
                        type = "transcription",
                        audio = new
                        {
                            input = new
                            {
                                format = new { type = "audio/pcm", rate = 16_000 },
                                transcription = new { model = model.ApiModelId, language = "lv" },
                                turn_detection = (object?)null,
                            },
                        },
                    },
                }, JsonOptions);
                await SendTextAsync(socket, setup, ct);
            },
            async (socket, pcm, _) =>
            {
                await SendTextAsync(socket, JsonSerializer.Serialize(new
                {
                    type = "input_audio_buffer.append",
                    audio = Convert.ToBase64String(pcm),
                }, JsonOptions), ct);
            },
            (root, state) =>
            {
                if (root["type"]?.GetValue<string>() == "session.updated") state.Started.TrySetResult();
                if (root["type"]?.GetValue<string>() == "error")
                    state.Error = root["error"]?["message"]?.GetValue<string>() ?? "Microsoft Voice Live transcription failed.";
                var type = root["type"]?.GetValue<string>();
                if (type is "conversation.item.input_audio_transcription.delta" or "conversation.item.input_audio_transcription.completed")
                {
                    var text = root["delta"]?.GetValue<string>() ?? root["transcript"]?.GetValue<string>() ?? "";
                    if (type.EndsWith(".completed", StringComparison.Ordinal))
                    {
                        state.Final.Append(text).Append(' ');
                        state.Interim = "";
                    }
                    else state.Interim = text;
                }
            },
            async socket =>
            {
                await SendTextAsync(socket, JsonSerializer.Serialize(
                    new { type = "input_audio_buffer.commit" }, JsonOptions), ct);
            },
            report, ct);
    }

    private static async Task<string> RunWebSocketTranscriptionAsync(
        Uri uri,
        string apiKey,
        string headerName,
        float[] samples,
        int targetRate,
        Func<ClientWebSocket, Task> configureAndStart,
        Func<ClientWebSocket, byte[], bool, Task> sendAudio,
        Action<JsonNode, LiveState> processMessage,
        Func<ClientWebSocket, Task> completeInput,
        Action<TranscriptionProgress> report,
        CancellationToken cancellationToken)
    {
        var pcm = EncodePcm16(samples, AudioTools.SpeechSampleRate, targetRate);
        using var socket = new ClientWebSocket();
        if (headerName == "Authorization")
            socket.Options.SetRequestHeader(headerName, "Bearer " + apiKey);
        else
            socket.Options.SetRequestHeader(headerName, apiKey);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var state = new LiveState();
        await socket.ConnectAsync(uri, cancellationToken);
        var receiver = ReceiveLoopAsync(socket, state, processMessage, report, linked.Token);
        try
        {
            await configureAndStart(socket);
            await state.Started.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            const int chunkBytes = 10_240;
            var chunkSamples = chunkBytes / sizeof(short);
            var totalSamples = pcm.Length / sizeof(short);
            for (var offset = 0; offset < pcm.Length; offset += chunkBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(chunkBytes, pcm.Length - offset);
                var chunk = pcm.AsSpan(offset, count).ToArray();
                await sendAudio(socket, chunk, offset + count == pcm.Length);
                var sentSamples = Math.Min(totalSamples, offset / sizeof(short) + count / sizeof(short));
                report(new TranscriptionProgress(TranscriptionStage.Transcribing,
                    sentSamples / (double)Math.Max(totalSamples, 1),
                    state.GetText()));
                var delay = TimeSpan.FromSeconds(Math.Min(chunkSamples, count / sizeof(short)) / (double)targetRate);
                await Task.Delay(delay, cancellationToken);
            }

            await completeInput(socket);
            if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Audio complete", cancellationToken);
            await receiver.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            var error = state.GetError();
            if (!string.IsNullOrWhiteSpace(error))
                throw new InvalidOperationException(Redact(error, apiKey));
            return state.GetFinalText();
        }
        catch
        {
            linked.Cancel();
            if (socket.State == WebSocketState.Open)
            {
                try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Cancelled", CancellationToken.None); }
                catch (WebSocketException) { }
            }
            try { await receiver; } catch (OperationCanceledException) { } catch (WebSocketException) { }
            throw;
        }
    }

    private static async Task ReceiveLoopAsync(
        ClientWebSocket socket, LiveState state, Action<JsonNode, LiveState> processMessage,
        Action<TranscriptionProgress> report, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (!ct.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;

            var json = Encoding.UTF8.GetString(message.ToArray());
            message.SetLength(0);
            var root = JsonNode.Parse(json);
            if (root is null) continue;
            lock (state.Sync) processMessage(root, state);
            report(new TranscriptionProgress(TranscriptionStage.Transcribing, 0,
                state.GetText()));
        }
    }

    private static async Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    private static void AddAudioFile(MultipartFormDataContent form, string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(GetMimeType(path));
        form.Add(content, "file", Path.GetFileName(path));
    }

    private static async Task<GeminiFileReference> UploadGeminiFileAsync(string path, string apiKey, CancellationToken ct)
    {
        var fileSize = new FileInfo(path).Length;
        var mimeType = GetMimeType(path);
        using var start = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/upload/v1beta/files")
        {
            Content = JsonContent.Create(new { file = new { display_name = Path.GetFileName(path) } }, options: JsonOptions),
        };
        start.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
        start.Headers.TryAddWithoutValidation("X-Goog-Upload-Protocol", "resumable");
        start.Headers.TryAddWithoutValidation("X-Goog-Upload-Command", "start");
        start.Headers.TryAddWithoutValidation("X-Goog-Upload-Header-Content-Length", fileSize.ToString());
        start.Headers.TryAddWithoutValidation("X-Goog-Upload-Header-Content-Type", mimeType);
        using var startResponse = await Http.SendAsync(start, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!startResponse.IsSuccessStatusCode)
            await ReadJsonAsync(startResponse, apiKey, "Google Gemini file upload", ct);
        if (!startResponse.Headers.TryGetValues("X-Goog-Upload-URL", out var uploadUrls) ||
            uploadUrls.SingleOrDefault() is not { } uploadUrl)
        {
            throw new InvalidDataException("Google Gemini did not return a resumable upload URL.");
        }
        if (!Uri.TryCreate(uploadUrl, UriKind.Absolute, out var uploadUri) ||
            uploadUri.Scheme != Uri.UriSchemeHttps ||
            !uploadUri.Host.Equals("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Google Gemini returned an invalid resumable upload URL.");
        }

        using var content = new StreamContent(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true));
        content.Headers.ContentLength = fileSize;
        using var upload = new HttpRequestMessage(HttpMethod.Post, uploadUri) { Content = content };
        upload.Headers.TryAddWithoutValidation("X-Goog-Upload-Offset", "0");
        upload.Headers.TryAddWithoutValidation("X-Goog-Upload-Command", "upload, finalize");
        using var uploadResponse = await Http.SendAsync(upload, HttpCompletionOption.ResponseHeadersRead, ct);
        var uploaded = await ReadJsonAsync(uploadResponse, apiKey, "Google Gemini file upload", ct);
        var file = uploaded["file"];
        return new GeminiFileReference(
            file?["name"]?.GetValue<string>() ?? throw new InvalidDataException("Google Gemini did not return a file ID."),
            file?["uri"]?.GetValue<string>() ?? throw new InvalidDataException("Google Gemini did not return a file URI."));
    }

    private static async Task<string?> DeleteGeminiFileAsync(string fileName, string apiKey)
    {
        if (!fileName.StartsWith("files/", StringComparison.Ordinal) ||
            fileName.AsSpan("files/".Length).IsEmpty ||
            fileName.AsSpan("files/".Length).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-"))
            return "Google Gemini returned an invalid temporary file ID. The uploaded audio may remain in your Google account.";

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Delete,
                $"https://generativelanguage.googleapis.com/v1beta/{fileName}");
            request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.IsSuccessStatusCode
                ? null
                : "Google Gemini transcription finished, but its temporary uploaded file could not be deleted. Google states Files API uploads are retained for up to 48 hours.";
        }
        catch (HttpRequestException)
        {
            return "Google Gemini transcription finished, but its temporary uploaded file could not be deleted. Google states Files API uploads are retained for up to 48 hours.";
        }
        catch (OperationCanceledException)
        {
            return "Google Gemini transcription finished, but its temporary uploaded file could not be deleted. Google states Files API uploads are retained for up to 48 hours.";
        }
    }

    private static async Task<JsonNode> ReadJsonAsync(
        HttpResponseMessage response, string apiKey, string providerName, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = body.Length > 800 ? body[..800] : body;
            throw new HttpRequestException(
                $"{providerName} returned HTTP {(int)response.StatusCode}: {Redact(detail, apiKey)}",
                null, response.StatusCode);
        }
        return JsonNode.Parse(body) ?? throw new InvalidDataException($"{providerName} returned an empty response.");
    }

    private static byte[] EncodePcm16(float[] samples, int sourceRate, int targetRate)
    {
        var count = (int)Math.Round(samples.Length * (double)targetRate / sourceRate);
        var bytes = new byte[count * sizeof(short)];
        for (var index = 0; index < count; index++)
        {
            var sourcePosition = index * (double)sourceRate / targetRate;
            var left = Math.Min((int)sourcePosition, samples.Length - 1);
            var right = Math.Min(left + 1, samples.Length - 1);
            var fraction = sourcePosition - left;
            var sample = (float)(samples[left] * (1 - fraction) + samples[right] * fraction);
            var value = (short)Math.Clamp((int)Math.Round(sample * short.MaxValue), short.MinValue, short.MaxValue);
            BitConverter.TryWriteBytes(bytes.AsSpan(index * sizeof(short), sizeof(short)), value);
        }
        return bytes;
    }

    private static byte[] CreatePcmWav(float[] samples)
    {
        var pcm = EncodePcm16(samples, AudioTools.SpeechSampleRate, AudioTools.SpeechSampleRate);
        using var output = new MemoryStream(44 + pcm.Length);
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcm.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(AudioTools.SpeechSampleRate);
        writer.Write(AudioTools.SpeechSampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
        return output.ToArray();
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".wav" or ".wave" => "audio/wav",
        ".mp3" => "audio/mpeg",
        ".m4a" or ".aac" => "audio/mp4",
        ".ogg" or ".opus" => "audio/ogg",
        ".flac" => "audio/flac",
        ".wma" => "audio/x-ms-wma",
        _ => "application/octet-stream",
    };

    private static bool TryGetHttpsEndpoint(string value, out UriBuilder endpoint)
    {
        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment) && uri.AbsolutePath is "" or "/" &&
            (uri.Host.EndsWith(".cognitiveservices.azure.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".services.ai.azure.com", StringComparison.OrdinalIgnoreCase)))
        {
            endpoint = new UriBuilder(uri);
            return true;
        }
        endpoint = new UriBuilder();
        return false;
    }

    private static string Redact(string value, string apiKey) =>
        string.IsNullOrEmpty(apiKey) ? value : value.Replace(apiKey, "[REDACTED]", StringComparison.Ordinal);

    private sealed class LiveState
    {
        public object Sync { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public StringBuilder Final { get; } = new();
        public string Interim { get; set; } = "";
        public string? Error { get; set; }

        public string GetText()
        {
            lock (Sync) return Final.ToString() + Interim;
        }

        public string GetFinalText()
        {
            lock (Sync) return Final.Length > 0 ? Final.ToString() : Interim;
        }

        public string? GetError()
        {
            lock (Sync) return Error;
        }

    }

    private sealed record GeminiFileReference(string Name, string Uri);
}
