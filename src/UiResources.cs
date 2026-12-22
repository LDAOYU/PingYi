using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace PingYi;

// Swap the dictionary as one unit. DynamicResource also updates strings in
// templates and popup contents, without recreating the current session.
internal static class UiResources
{
    private static ResourceDictionary? active;

    internal static void Apply(string tag)
    {
        if (active!=null && Ui.Current==tag) return;
        Ui.Select(tag);
        var next = new ResourceDictionary();
        foreach (var key in Ui.Keys) next["ui."+key]=Ui.T(key);
        next["UiFont"] = new FontFamily(Ui.Current switch
        {
            "ja"=>"Yu Gothic UI, Meiryo UI, Segoe UI",
            "ko"=>"Malgun Gothic, Segoe UI",
            "zh-Hant"=>"Microsoft JhengHei UI, Microsoft YaHei UI",
            "en"=>"Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI",
            _=>"Microsoft YaHei UI, Segoe UI"
        });
        next["UiCulture"] = XmlLanguage.GetLanguage(Ui.Current);
        var dictionaries=Application.Current.Resources.MergedDictionaries;
        if (active!=null) dictionaries[dictionaries.IndexOf(active)]=next;
        else dictionaries.Add(next);
        active=next;
    }
}
