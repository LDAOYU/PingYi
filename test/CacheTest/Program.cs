using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using PingYi;

// No real profile, API request, OCR, or translation engine. The child can only
// reopen a test directory identified by a GUID in the temporary directory.
bool reader = args.Length == 2 && args[0] == "--read";
Guid id = reader ? Guid.ParseExact(args[1],"N") : Guid.NewGuid();
var root = Path.Combine(Path.GetTempPath(),"PingYi.CacheTest-"+id.ToString("N"));
Settings.Root = root;
var file = Path.Combine(root,"translation-cache.dat");
var settingsFile = Path.Combine(root,"settings.json");
const string marker = """{"fixture":"untouched"}""";
const string keyA = "synthetic-only-alpha", keyB = "synthetic-only-beta";
const string first = "The paper boat is drifting downstream.";
const string second = "Please close the amber window.";
const string missing = "The snow is melting.";
var batch = new Dictionary<string,string> { [first]="纸船正顺流而下。", [second]="请关上琥珀色的窗户。" };
var online = new Settings
{
    Online=true, Custom=true, Language="en-US", Endpoint="https://provider.invalid/v1/",
    Model="test-model", ApiKey=keyA
};
string scope = TranslationCache.Scope(online);
string alternate = TranslationCache.Scope(online with {ApiKey=keyB,Endpoint="https://provider.invalid/v1/chat/completions"});
string[] others =
{
    TranslationCache.Scope(online with {Language="fr-FR"}),
    TranslationCache.Scope(online with {Model="second-model"}),
    TranslationCache.Scope(online with {Endpoint="https://other.invalid/v1"}),
    TranslationCache.Scope(online with {Endpoint="https://provider.invalid/v2"}),
    TranslationCache.Scope(online with {Online=false})
};

static void Check(bool ok,string name)
{
    if (!ok) throw new Exception("FAIL "+name);
    Console.WriteLine("PASS "+name);
}

async Task Verify(TranslationCache cache)
{
    var generation = cache.Generation;
    var found = await cache.LookupAsync(alternate,new[]{second,missing,first,second},generation);
    Check(found.Count==batch.Count && batch.All(p=>found.TryGetValue(p.Key,out var text) && text==p.Value),
        "Batched hits, duplicate key and miss with a different API key and equivalent endpoint");
    for (int i=0;i<others.Length;i++)
    {
        var isolated = await cache.LookupAsync(others[i],new[]{first,second},generation);
        Check(isolated.Count==1 && isolated[first]==$"独立译文 {i}","Independent scope "+i);
    }
    Check(await cache.CountAsync()==batch.Count+others.Length,"Persistent count across scopes");
}

if (reader)
{
    Check(File.ReadAllText(settingsFile)==marker && File.Exists(file),"Child reopened the synthetic profile");
    using var reopened = new TranslationCache(root);
    await Verify(reopened);
    return;
}

if (Directory.Exists(root)) throw new IOException("Test directory collision.");
Directory.CreateDirectory(root);
try
{
    File.WriteAllText(settingsFile,marker);
    Check(others.Append(scope).Distinct().Count()==others.Length+1,"Language, model, provider, path and offline isolation");
    Check(scope==alternate && scope==TranslationCache.Scope(online with {ApiKey=keyB}) &&
        !scope.Contains(keyA) && !scope.Contains(keyB),"API key independent scope");
    Task[] pending;
    using (var writer = new TranslationCache(root))
    {
        Check(await writer.CountAsync()==0,"Empty cache");
        long generation=writer.Generation;
        await writer.StoreAsync(scope,batch,generation);
        await writer.StoreAsync(alternate,batch,generation);
        pending=others.Select((s,i)=>writer.StoreAsync(s,new Dictionary<string,string>
            { [first]=$"独立译文 {i}" },generation)).ToArray();
        // Dispose immediately without awaiting the queued operations.
    }
    Check(pending.All(task=>task.IsCompletedSuccessfully),"Dispose drained pending stores");
    var contents = File.ReadAllBytes(file);
    var probes = batch.Keys.Concat(batch.Values).Append(keyA).Append(keyB);
    Check(contents.Length>0 && probes.All(s=>new[]{s,JsonSerializer.Serialize(s).Trim('"')}.All(value=>
        contents.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value))<0 &&
        contents.AsSpan().IndexOf(Encoding.Unicode.GetBytes(value))<0)),"No plaintext source, target or API key in the data file");

    var start = new ProcessStartInfo(Environment.ProcessPath!)
        { WorkingDirectory=root, UseShellExecute=false, CreateNoWindow=true };
    if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add("--read");
    start.ArgumentList.Add(id.ToString("N"));
    using (var child = Process.Start(start) ?? throw new InvalidOperationException("Could not launch cache reader."))
    {
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Check(child.ExitCode==0 && child.Id!=Environment.ProcessId,"Read persisted entries in another process");
    }

    using (var cache = new TranslationCache(root))
    {
        await Verify(cache);
        long old = cache.Generation;
        await cache.ClearAsync();
        Check(cache.Generation!=old && await cache.CountAsync()==0,"Clear invalidated old generation");
        await cache.StoreAsync(scope,batch,old);
        Check(await cache.CountAsync()==0 && (await cache.LookupAsync(scope,new[]{first},cache.Generation)).Count==0,
            "Late pre-clear response cannot repopulate the cache");
        Check(File.ReadAllText(settingsFile)==marker,"Clear left the neighbouring settings file untouched");
    }
    using (var cache = new TranslationCache(root))
        Check(await cache.CountAsync()==0,"Cleared state survived reopening");

    File.WriteAllText(file,"Not a valid cache file");
    using (var cache = new TranslationCache(root))
    {
        try
        {
            Check((await cache.LookupAsync(scope,new[]{first,second},cache.Generation)).Count==0,
                "Corrupt cache yielded no translations");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or CryptographicException or JsonException or FormatException)
        {
            Console.WriteLine("PASS Corrupt cache reported "+ex.GetType().Name);
        }
        await cache.ClearAsync();
        await cache.StoreAsync(scope,batch,cache.Generation);
    }
    using (var cache = new TranslationCache(root))
        Check(await cache.CountAsync()==batch.Count &&
            (await cache.LookupAsync(scope,new[]{first},cache.Generation))[first]==batch[first],
            "Clear and reuse after corruption persisted across reopening");
    Check(File.ReadAllText(settingsFile)==marker,"Recovery preserved settings");
    using (var cache = new TranslationCache(root))
    {
        await cache.ClearAsync();
        var rows = Enumerable.Range(1,16001).ToDictionary(i=>"row "+i,i=>"译文 "+i);
        await cache.StoreAsync(scope,rows,cache.Generation);
        var entries=await cache.LookupAsync(scope,new[]{"row 1","row 16001"},cache.Generation);
        Check(await cache.CountAsync()<=16000 && !entries.ContainsKey("row 1") &&
            entries["row 16001"]=="译文 16001","Entry limit keeps the newest translations");
        await cache.ClearAsync();
        string longValue=new string('测',620);
        await cache.StoreAsync(scope,Enumerable.Range(1,5200).ToDictionary(i=>"line "+i,i=>longValue+i),
            cache.Generation);
        Check(new FileInfo(file).Length<=8*1024*1024 && await cache.CountAsync()<5200,
            "Large translations stay within the encrypted byte limit");
    }
    using (var cache = new TranslationCache(root))
    {
        var results=await cache.LookupAsync(scope,new[]{"line 5200"},cache.Generation);
        Check(results["line 5200"].EndsWith("5200"),"Trimmed cache survives restart");
        var pendingWrite=cache.StoreAsync(scope,batch,cache.Generation);
        var clear=cache.ClearAsync();
        await Task.WhenAll(pendingWrite,clear);
        Check(await cache.CountAsync()==0 && !File.Exists(file) && !File.Exists(file+".tmp"),
            "Clearing while a write is queued leaves neither snapshot nor temp file");
    }
}
finally
{
    // Only remove files belonging to this generated directory.
    foreach (var path in Directory.EnumerateFiles(root)) File.Delete(path);
    Directory.Delete(root);
}
