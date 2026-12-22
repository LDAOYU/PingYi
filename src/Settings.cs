using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PingYi;

internal sealed record Settings
{
    public int Refresh { get; set; } = 1;
    public int Style { get; set; }
    public string Language { get; set; } = "en-US";
    public string Endpoint { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-flash";
    public string SavedKey { get; set; } = "";
    public string SavedOrigin { get; set; } = "";
    public bool Custom { get; set; }
    public int PointerWidth { get; set; } = 480;
    public int PointerHeight { get; set; } = 320;
    public int PointerRadius { get; set; } = 12;
    public int PointerDwellMs { get; set; } = 1500;
    public bool PointerFrame { get; set; } = true;
    public bool PointerAutoMove { get; set; } = true;
    public bool KeepTranslations { get; set; }
    public int FontPercent { get; set; } = 100;
    // Source text on screen: auto, upright, clockwise, counterclockwise, upside down.
    public int Orientation { get; set; }
    public bool EnhanceSmallText { get; set; } = true;
    public bool DynamicRefresh { get; set; } = true;
    public bool PersistCache { get; set; } = true;
    public int SmallTextScale { get; set; } // 0 = automatic, 2..8 = requested OCR magnification.
    public Dictionary<HotAction,string> Shortcuts { get; set; } = new();
    [JsonIgnore] public bool Online { get; set; }
    [JsonIgnore] public string ApiKey { get; set; } = "";
    [JsonIgnore] public int Delay => Refresh switch { 0 => 0, 2 => 750, 3 => 3000, _ => 1500 };
    internal static string Root { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PingYi");
    private static string FilePath => Path.Combine(Root, "settings.json");

    internal static Settings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            s.Shortcuts ??= new();
            s.FontPercent = Math.Clamp(s.FontPercent,70,160);
            if (s.Orientation is < 0 or > 4) s.Orientation = 0;
            if (s.SmallTextScale is < 2 or > 8) s.SmallTextScale = 0;
            s.PointerWidth = Math.Clamp(s.PointerWidth, 100, 2560);
            s.PointerHeight = Math.Clamp(s.PointerHeight, 60, 1600);
            s.PointerRadius = Math.Clamp(s.PointerRadius, 2, 80);
            s.PointerDwellMs = Math.Clamp(s.PointerDwellMs, 100, 10000);
            if (!string.IsNullOrEmpty(s.SavedKey) && string.Equals(s.SavedOrigin, s.Endpoint, StringComparison.Ordinal))
                try
                {
                    s.ApiKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.SavedKey),
                        null, DataProtectionScope.CurrentUser));
                }
                catch { s.SavedKey = ""; }
            return s;
        }
        catch { return new Settings(); }
    }

    internal void Save(bool storeKey)
    {
        SavedKey = storeKey && ApiKey.Length > 0 ? Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(ApiKey), null, DataProtectionScope.CurrentUser)) : "";
        SavedOrigin = SavedKey.Length > 0 ? Endpoint : "";
        Directory.CreateDirectory(Root);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}
