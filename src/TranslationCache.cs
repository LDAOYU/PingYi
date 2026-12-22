using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PingYi;

// Shared by the application's sessions. Only encrypted snapshots leave memory.
// The key is a digest of the translation context and normalized source text.
internal sealed class TranslationCache : IDisposable
{
    private const int MaxEntries = 16000, MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("PingYi/translation-cache/v1");
    private readonly string file;
    private readonly object gate = new();
    private Task last = Task.CompletedTask;
    private Dictionary<string,string>? entries;
    private long generation;
    private bool disposed;

    internal TranslationCache(string root) => file = Path.Combine(root,"translation-cache.dat");
    internal long Generation => Interlocked.Read(ref generation);

    internal static string Scope(Settings settings)
    {
        // Use the actual chat URL so /v1 and /v1/chat/completions share entries.
        // The provider key is deliberately absent, including after key rotation.
        var context = new[] {
            "v1",settings.Language.Trim().ToLowerInvariant(),settings.TargetLanguage,
            settings.Online ? Remote.Validate(settings).AbsoluteUri : "offline",
            settings.Online ? settings.Model.Trim() : "opus-mt-en-zh-1.9"
        };
        return Digest(JsonSerializer.Serialize(context));
    }

    private static string Digest(string text) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // A single worker queue orders reads, atomic file replacement and clear
    // without doing encryption or disk I/O on the WPF dispatcher.
    private Task<T> Enqueue<T>(Func<T> work)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var next = last.ContinueWith(_ => work(),CancellationToken.None,
                TaskContinuationOptions.None,TaskScheduler.Default);
            last = next;
            return next;
        }
    }

    internal Task<int> CountAsync() => Enqueue(() => Load().Count);

    // Mixed mode shares the manual language partitions, but still performs
    // a single disk lookup and one encrypted write per translation batch.
    private static string CacheKey(string scope, string text, IReadOnlyDictionary<string,string>? sources)
    {
        if (sources is {Count:>0} && sources.TryGetValue(MixedText.Source(text),out var detected)) scope=detected;
        return Digest(scope+text);
    }

    internal Task<Dictionary<string,string>> LookupAsync(string scope, IReadOnlyList<string> originals, long generation,
        IReadOnlyDictionary<string,string>? sources = null)
        => Enqueue(() =>
        {
            var found = new Dictionary<string,string>(StringComparer.Ordinal);
            if (generation != Generation) return found;
            var saved = Load();
            if (saved.Count != 0)
                foreach (var text in originals)
                    if (saved.TryGetValue(CacheKey(scope,text,sources),out var translation))
                        found[text] = translation;
            return found;
        });

    internal Task StoreAsync(string scope, IReadOnlyDictionary<string,string> translations, long generation,
        IReadOnlyDictionary<string,string>? sources = null)
        => Enqueue(() =>
        {
            if (generation != Generation || translations.Count == 0) return false;
            var saved = Load();
            Dictionary<string,string>? next = null;
            foreach (var (original,translation) in translations)
            {
                if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(translation) ||
                    original == translation || translation.Length > 650) continue;
                var key = CacheKey(scope,original,sources);
                if (saved.TryGetValue(key,out var old) && old == translation) continue;
                next ??= new Dictionary<string,string>(saved,StringComparer.Ordinal);
                next[key] = translation;
            }
            if (next == null || generation != Generation) return false;
            if (next.Count > MaxEntries) next = Newest(next, MaxEntries * 9/10);
            // Leave space for the protection envelope. Trim older entries in
            // batches rather than repeatedly rewriting individual old rows.
            while (true)
            {
                var plain = JsonSerializer.SerializeToUtf8Bytes(next,Json);
                try
                {
                    if (plain.Length <= MaxBytes - 4096)
                    {
                        var encrypted = ProtectedData.Protect(plain,Purpose,DataProtectionScope.CurrentUser);
                        if (generation != Generation) return false;
                        if (encrypted.Length <= MaxBytes)
                        {
                            Save(encrypted);
                            entries = next;
                            return true;
                        }
                    }
                }
                finally { CryptographicOperations.ZeroMemory(plain); }
                next = Newest(next,next.Count*3/4);
            }
        });

    private static Dictionary<string,string> Newest(Dictionary<string,string> table,int count) =>
        table.TakeLast(count).ToDictionary(row=>row.Key,row=>row.Value,StringComparer.Ordinal);

    private Dictionary<string,string> Load()
    {
        if (entries != null) return entries;
        var info = new FileInfo(file);
        if (!info.Exists) return entries = new(StringComparer.Ordinal);
        if (info.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(file),Purpose,DataProtectionScope.CurrentUser);
        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<string,string>>(plain,Json);
            if (data == null || data.Count > MaxEntries ||
                data.Any(row=>row.Key.Length!=44 || row.Value is not {Length: >0 and <=650}))
                throw new InvalidDataException();
            return entries = data;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private void Save(byte[] encrypted)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file+".tmp";
        try
        {
            File.WriteAllBytes(temp,encrypted);
            File.Move(temp,file,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal Task ClearAsync()
    {
        lock (gate)
        {
            // Invalidate responses whose network requests started before the
            // button was pressed, even if they finish after deletion.
            Interlocked.Increment(ref generation);
            return Enqueue(() =>
            {
                entries = null;
                try
                {
                    File.Delete(file+".tmp");
                    File.Delete(file);
                }
                catch (DirectoryNotFoundException) { /* The profile has no cache yet. */ }
                return true;
            });
        }
    }

    public void Dispose()
    {
        Task pending;
        lock (gate) { disposed = true; pending = last; }
        // The caller observes errors on the original task. A failed cache write
        // must never prevent the app from exiting or the previous file loading.
        try { pending.GetAwaiter().GetResult(); }
        catch (Exception) when (pending.IsFaulted) { }
        entries = null;
    }
}
