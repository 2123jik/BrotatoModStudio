using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BrotatoModManager.UI.Services;

namespace BrotatoModManager.UI.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
}

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Predicate<object?>? _canExecute;
    private bool _isRunning;

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public AsyncRelayCommand(Func<object?, Task> execute, Predicate<object?>? canExecute = null)
        : this(execute, canExecute, false) { }

    private AsyncRelayCommand(Func<object?, Task> execute, Predicate<object?>? canExecute, bool _)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => !_isRunning && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _isRunning = true;
        CommandManager.InvalidateRequerySuggested();
        try { await _execute(parameter); }
        finally { _isRunning = false; CommandManager.InvalidateRequerySuggested(); }
    }
}

public static class ThumbnailCacheService
{
    private static HttpClient Http => SharedHttp.Quick;

    private static string CacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BrotatoModCli", "cache", "thumbnails");

    public static ImageSource? TryLoadCached(string modId)
    {
        try
        {
            var safeId = string.Concat(modId.Where(char.IsLetterOrDigit));
            if (string.IsNullOrEmpty(safeId)) return null;
            var localFile = Path.Combine(CacheDir, $"{safeId}.img");
            if (!File.Exists(localFile) || new FileInfo(localFile).Length == 0) return null;
            return DecodeFrozen(File.ReadAllBytes(localFile));
        }
        catch { return null; }
    }

    public static async Task<ImageSource?> GetOrDownloadAsync(string modId, string? previewUrl, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            var safeId = string.Concat(modId.Where(char.IsLetterOrDigit));
            if (string.IsNullOrEmpty(safeId)) return null;

            var localFile = Path.Combine(CacheDir, $"{safeId}.img");
            if (File.Exists(localFile) && new FileInfo(localFile).Length > 0)
                return DecodeFrozen(await File.ReadAllBytesAsync(localFile, ct));

            if (string.IsNullOrWhiteSpace(previewUrl)) return null;
            var bytes = await Http.GetByteArrayAsync(previewUrl, ct);
            if (bytes.Length == 0) return null;

            await File.WriteAllBytesAsync(localFile, bytes, ct);
            return DecodeFrozen(bytes);
        }
        catch { return null; }
    }

    private static ImageSource? DecodeFrozen(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 320;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}

public static class WorkshopMetaCacheService
{
    private static readonly object Sync = new();
    private static Dictionary<string, RichWorkshopMetadata>? _cache;

    private static string CacheFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BrotatoModCli", "cache", "workshop_meta.json");

    public static Dictionary<string, RichWorkshopMetadata> GetSnapshot()
    {
        lock (Sync)
            return new Dictionary<string, RichWorkshopMetadata>(LoadAll(), StringComparer.OrdinalIgnoreCase);
    }

    public static Dictionary<string, RichWorkshopMetadata> LoadAll()
    {
        lock (Sync)
        {
            if (_cache is not null) return _cache;
            if (!File.Exists(CacheFile))
            {
                _cache = new Dictionary<string, RichWorkshopMetadata>(StringComparer.OrdinalIgnoreCase);
                return _cache;
            }
            try
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, RichWorkshopMetadata>>(File.ReadAllText(CacheFile));
                _cache = loaded is not null
                    ? new Dictionary<string, RichWorkshopMetadata>(loaded, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, RichWorkshopMetadata>(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                _cache = new Dictionary<string, RichWorkshopMetadata>(StringComparer.OrdinalIgnoreCase);
            }
            return _cache;
        }
    }

        public static void UpsertRange(IEnumerable<RichWorkshopMetadata> items)

    {

        lock (Sync)

        {

            var dict = LoadAll();

            foreach (var item in items)

            {

                if (dict.TryGetValue(item.ModId, out var old))

                {

                    var titles = MergeDict(old.LocalizedTitles, item.LocalizedTitles);

                    var descs = MergeDict(old.LocalizedDescriptions, item.LocalizedDescriptions);

                    dict[item.ModId] = item with

                    {

                        LocalizedTitles = titles,

                        LocalizedDescriptions = descs

                    };

                }

                else

                {

                    dict[item.ModId] = item;

                }

            }

            try

            {

                Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);

                var json = JsonSerializer.Serialize(dict, new JsonSerializerOptions

                {

                    WriteIndented = true,

                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping

                });

                File.WriteAllText(CacheFile, json, new UTF8Encoding(false));

            }

            catch { }

        }

    }



    private static Dictionary<string, string>? MergeDict(

        Dictionary<string, string>? existing,

        Dictionary<string, string>? incoming)

    {

        if (existing is null && incoming is null) return null;

        var merged = existing is not null

            ? new Dictionary<string, string>(existing, StringComparer.OrdinalIgnoreCase)

            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (incoming is not null)

        {

            foreach (var kv in incoming)

            {

                if (!string.IsNullOrWhiteSpace(kv.Value))

                    merged[kv.Key] = kv.Value;

            }

        }

        return merged.Count > 0 ? merged : null;

    }
}

public static class RecentCollectionsCacheService
{
    private static readonly object Sync = new();

    private static string CacheFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BrotatoModCli", "cache", "recent_collections.json");

    public static List<WorkshopCollectionSummary> LoadAll()
    {
        lock (Sync)
        {
            if (!File.Exists(CacheFile)) return new List<WorkshopCollectionSummary>();
            try
            {
                return JsonSerializer.Deserialize<List<WorkshopCollectionSummary>>(File.ReadAllText(CacheFile))
                       ?? new List<WorkshopCollectionSummary>();
            }
            catch { return new List<WorkshopCollectionSummary>(); }
        }
    }

    public static void Upsert(WorkshopCollectionSummary item)
    {
        lock (Sync)
        {
            var list = LoadAll();
            list.RemoveAll(x => x.CollectionId.Equals(item.CollectionId, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, item);
            if (list.Count > 24) list = list.Take(24).ToList();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
                var json = JsonSerializer.Serialize(list, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                File.WriteAllText(CacheFile, json, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}

public static class TranslationCacheService
{
    private static readonly object Sync = new();
    private static Dictionary<string, string>? _cache;

    private static string CacheFile => Path.Combine(AppConstants.LocalCacheDir, "translations.json");

    private static string MakeKey(string sourceText, string targetLang)
    {
        var norm = sourceText.Trim();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{targetLang}|{norm}")))[..24].ToLowerInvariant();
        return $"{targetLang}|{hash}";
    }

    public static string? TryGet(string? sourceText, string targetLang)
    {
        if (string.IsNullOrWhiteSpace(sourceText)) return null;
        var key = MakeKey(sourceText, targetLang);
        lock (Sync)
        {
            return LoadAll().TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val : null;
        }
    }

    public static void Set(string sourceText, string targetLang, string translatedText)
    {
        if (string.IsNullOrWhiteSpace(sourceText) || string.IsNullOrWhiteSpace(translatedText)) return;
        var key = MakeKey(sourceText, targetLang);
        lock (Sync)
        {
            var dict = LoadAll();
            dict[key] = translatedText;
            SaveAll(dict);
        }
    }

    private static Dictionary<string, string> LoadAll()
    {
        if (_cache is not null) return _cache;
        if (!File.Exists(CacheFile))
        {
            _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return _cache;
        }
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CacheFile, Encoding.UTF8));
            _cache = loaded is not null
                ? new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        return _cache;
    }

    private static void SaveAll(Dictionary<string, string> dict)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            var tmp = CacheFile + ".tmp";
            var json = JsonSerializer.Serialize(dict, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, CacheFile, overwrite: true);
        }
        catch { }
    }
}

public static partial class TextTranslatorService
{
    private static HttpClient Http => SharedHttp.Quick;

    public static string CleanSteamBbCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Replace("\r\n", "\n");
        s = Regex.Replace(s, @"\[img[^\]]*\].*?\[/img\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, @"\[previewyoutube=[^\]]*\].*?\[/previewyoutube\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, @"\[url=([^\]]+)\](.*?)\[/url\]", "$2", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, @"\[h[1-6]\]", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\[/h[1-6]\]", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\[\*\]", "\n• ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\[/?(?:b|i|u|s|strike|code|list|olist|ul|ol|quote|spoiler|table|tr|td|th|cell|noparse|indent|hr|p|center|left|right|fill|color|bgcolor|fgcolor|font|font_size|size|outline_size|outline_color|wave|pulse|tornado|shake|fade|rainbow|hint|meta|url)(?:[=\s][^\]]*)?\]", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\n{3,}", "\n\n");
        return s.Trim();
    }

    public static async Task<string> TranslateWithAiAsync(string text, string targetLang, UiSettings settings, CancellationToken ct = default)
    {
        var baseUrl = settings.AiTranslateBaseUrl?.Trim() ?? "";
        var model = settings.AiTranslateModel?.Trim() ?? "";
        if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(model))
            throw new InvalidOperationException("请先填写 Base URL 和模型名。");

        var trimmedBase = baseUrl.TrimEnd('/');
        var endpoint = trimmedBase.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmedBase
            : $"{trimmedBase}/chat/completions";

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException($"无效的 Base URL: {baseUrl}");

        var langName = targetLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "Simplified Chinese"
            : (targetLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "English" : targetLang);

        var payload = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0.1,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = $"You are a game mod description translator. Translate the text into {langName}. Preserve line breaks, bullet points, numbers, and code/mod identifiers. Output ONLY the translated text with no explanation or thinking."
                },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = text
                }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(settings.AiTranslateApiKey))
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {settings.AiTranslateApiKey.Trim()}");

        using var resp = await SharedHttp.Default.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {(body.Length > 200 ? body[..200] : body)}");

        var root = JsonNode.Parse(body);
        var content = root?["choices"]?[0]?["message"]?["content"]?.ToString();
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("AI 返回内容为空。");

        content = Regex.Replace(content, @"<think>.*?</think>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline).Trim();
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("AI 返回的译文为空。");
        return content;
    }

    public static async Task<string> TranslateAsync(string text, string targetLang = "zh-CN", CancellationToken ct = default, bool forceRefresh = false)
    {
        if (!forceRefresh && TranslationCacheService.TryGet(text, targetLang) is { } cached)
            return cached;

        var settings = UiSettings.Load();
        if (!string.IsNullOrWhiteSpace(settings.AiTranslateBaseUrl) && !string.IsNullOrWhiteSpace(settings.AiTranslateModel))
        {
            try
            {
                var aiClean = text.Length > 4000 ? text[..4000] + "\n..." : text;
                var aiRes = await TranslateWithAiAsync(aiClean, targetLang, settings, ct);
                if (!string.IsNullOrWhiteSpace(aiRes))
                {
                    TranslationCacheService.Set(text, targetLang, aiRes);
                    return aiRes;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }

        var clean = text.Length > 2400 ? text[..2400] + "\n..." : text;

        // 1. 尝试 Google GTX（速度快、长文本一次完成）
        try
        {
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={Uri.EscapeDataString(targetLang)}&dt=t&q={Uri.EscapeDataString(clean)}";
            using var resp = await Http.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?.AsArray();
                if (root?[0] is JsonArray sentences)
                {
                    var sb = new StringBuilder();
                    foreach (var part in sentences)
                        sb.Append(part?[0]?.ToString());
                    var res = sb.ToString().Trim();
                    if (!string.IsNullOrEmpty(res))
                    {
                        TranslationCacheService.Set(text, targetLang, res);
                        return res;
                    }
                }
            }
        }
        catch { }

        // 2. 备用 MyMemory 免费接口（国内直连可用，按 450 字分段）
        var chunks = SplitChunks(clean, 450);
        var output = new StringBuilder();
        foreach (var chunk in chunks)
        {
            var url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(chunk)}&langpair=autodetect|{Uri.EscapeDataString(targetLang)}";
            using var resp = await Http.GetAsync(url, ct);
            resp.EnsureSuccessStatusCode();
            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            var translated = json?["responseData"]?["translatedText"]?.ToString();
            if (!string.IsNullOrWhiteSpace(translated))
                output.AppendLine(translated.Trim());
        }

        var final = output.ToString().Trim();
        if (string.IsNullOrEmpty(final)) throw new Exception("翻译接口暂不可用，请检查网络。");
        TranslationCacheService.Set(text, targetLang, final);
        return final;
    }

    private static List<string> SplitChunks(string text, int maxLen)
    {
        var list = new List<string>();
        var lines = text.Split('\n');
        var cur = new StringBuilder();
        foreach (var line in lines)
        {
            if (cur.Length + line.Length + 1 > maxLen && cur.Length > 0)
            {
                list.Add(cur.ToString());
                cur.Clear();
            }
            if (line.Length > maxLen)
            {
                if (cur.Length > 0) { list.Add(cur.ToString()); cur.Clear(); }
                for (int i = 0; i < line.Length; i += maxLen)
                    list.Add(line.Substring(i, Math.Min(maxLen, line.Length - i)));
            }
            else
            {
                if (cur.Length > 0) cur.Append('\n');
                cur.Append(line);
            }
        }
        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }
}