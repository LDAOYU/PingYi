using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PingYi;

// Language choices are independent of the installed Windows OCR packs.
// The preview is local, even when a remote model is selected.
internal sealed record TranslationLanguage(string Tag, string Name, string EnglishName,
    string NewProject, string OpenFile, string SaveAs)
{
    // Match the existing automatic and Windows source partitions where
    // possible, including machines without those Windows language packs.
    internal string SourceTag => Tag switch
    {
        "en"=>"en-US", "ja"=>"ja-JP", "ko"=>"ko-KR",
        "zh-Hans"=>"zh-Hans-CN", "zh-Hant"=>"zh-Hant-TW",
        _=>Tag
    };

    internal static readonly TranslationLanguage[] Choices =
    {
        new("zh-Hans", "简体中文", "Simplified Chinese", "新建项目", "打开文件", "另存为"),
        new("zh-Hant", "繁体中文", "Traditional Chinese", "新增專案", "開啟檔案", "另存新檔"),
        new("en", "英语", "English", "New Project", "Open File", "Save As"),
        new("ja", "日语", "Japanese", "新規作成", "ファイルを開く", "名前を付けて保存"),
        new("ko", "韩语", "Korean", "새 프로젝트", "파일 열기", "다른 이름으로 저장"),
        new("fr", "法语", "French", "Nouveau projet", "Ouvrir", "Enregistrer sous"),
        new("de", "德语", "German", "Neues Projekt", "Datei öffnen", "Speichern unter"),
        new("es", "西班牙语", "Spanish", "Nuevo proyecto", "Abrir archivo", "Guardar como"),
        new("pt", "葡萄牙语", "Portuguese", "Novo projeto", "Abrir arquivo", "Salvar como"),
        new("it", "意大利语", "Italian", "Nuovo progetto", "Apri file", "Salva con nome"),
        new("ru", "俄语", "Russian", "Новый проект", "Открыть файл", "Сохранить как"),
        new("uk", "乌克兰语", "Ukrainian", "Новий проєкт", "Відкрити файл", "Зберегти як"),
        new("vi", "越南语", "Vietnamese", "Dự án mới", "Mở tệp", "Lưu thành"),
        new("th", "泰语", "Thai", "โครงการใหม่", "เปิดไฟล์", "บันทึกเป็น"),
        new("id", "印尼语", "Indonesian", "Proyek baru", "Buka berkas", "Simpan sebagai"),
        new("ms", "马来语", "Malay", "Projek baharu", "Buka fail", "Simpan sebagai"),
        new("nl", "荷兰语", "Dutch", "Nieuw project", "Bestand openen", "Opslaan als"),
        new("pl", "波兰语", "Polish", "Nowy projekt", "Otwórz plik", "Zapisz jako"),
        new("tr", "土耳其语", "Turkish", "Yeni proje", "Dosya aç", "Farklı kaydet"),
        new("sv", "瑞典语", "Swedish", "Nytt projekt", "Öppna fil", "Spara som"),
        new("cs", "捷克语", "Czech", "Nový projekt", "Otevřít soubor", "Uložit jako"),
        new("hi", "印地语", "Hindi", "नई परियोजना", "फ़ाइल खोलें", "इस रूप में सहेजें"),
        new("ar", "阿拉伯语", "Arabic", "مشروع جديد", "فتح ملف", "حفظ باسم"),
        new("he", "希伯来语", "Hebrew", "פרויקט חדש", "פתיחת קובץ", "שמירה בשם")
    };

    internal static TranslationLanguage? Match(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var parts = tag.Split('-');
        string code = parts[0].ToLowerInvariant();
        if (code == "zh")
            code = Array.Exists(parts, p => p.ToLowerInvariant() is "hant" or "tw" or "hk" or "mo")
                ? "zh-Hant" : "zh-Hans";
        return Array.Find(Choices, item => item.Tag == code);
    }
}

internal sealed record Settings
{
    public int Refresh { get; set; } = 1;
    public int Style { get; set; }
    public string UiLanguage { get; set; } = "zh-Hans";
    public string Language { get; set; } = "en-US";
    public string TargetLanguage { get; set; } = "zh-Hans";
    internal bool EnglishSource => Language.Equals("en",StringComparison.OrdinalIgnoreCase) ||
        Language.StartsWith("en-",StringComparison.OrdinalIgnoreCase);
    internal bool EnglishToSimplified => EnglishSource && TargetLanguage == "zh-Hans";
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
    public bool Online { get; set; }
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
            s.UiLanguage = Ui.Normalize(s.UiLanguage);
            if (string.IsNullOrWhiteSpace(s.Language)) s.Language = "en-US";
            s.TargetLanguage = TranslationLanguage.Match(s.TargetLanguage)?.Tag ?? "zh-Hans";
            s.Endpoint ??= "";
            s.Model ??= "";
            s.SavedKey ??= "";
            s.SavedOrigin ??= "";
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
        SavePreferences();
    }

    // Panel changes must never opt a session-only key into storage.
    internal void SavePreferences()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}
